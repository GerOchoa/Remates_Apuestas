namespace Remates.Dominio;

public sealed record LiquidacionDeRemate(
    long RemateId,
    long NumeroRemate,
    decimal Pozo,
    decimal Comision,
    decimal AlGanador,
    string? BoletoGanador,
    int Reintegros);

public sealed record ResultadoLiquidacion(Carrera Carrera, IReadOnlyList<LiquidacionDeRemate> Remates)
{
    public decimal TotalPozos => Remates.Sum(r => r.Pozo);
    public decimal TotalComision => Remates.Sum(r => r.Comision);
    public decimal TotalAPagar => Remates.Sum(r => r.AlGanador) + ImporteReintegrado;
    public decimal ImporteReintegrado { get; init; }
}

/// <summary>
/// Carga del sport (resultado oficial) y liquidación de todos los pozos
/// de la carrera. Las reglas son las mismas que traía el sistema
/// anterior, con la aritmética hecha de una sola vez y auditable:
///
///  * Un caballo RETIRADO devuelve el 100% de lo apostado, sin comisión,
///    y su plata SALE del pozo (no la cobra el ganador).
///  * Si después de los retiros queda un solo caballo en juego dentro del
///    pozo, ese boleto también cobra el 100% sin comisión: no hubo
///    competencia real.
///  * Se paga al boleto del caballo mejor puesto (1°, si no 2°, ... hasta
///    6°) que efectivamente tenga boleto vendido en ese pozo — no hace
///    falta que haya boleto sobre el 1er puesto. Si ninguno de los
///    puestos cargados tiene boleto en el pozo, nadie ganó: se reintegra
///    todo, sin comisión.
///  * En el caso normal: comisión = pozo x retención, y el boleto del
///    caballo mejor puesto jugado cobra el resto (pozo - comisión).
///  * EMPATE en el ganador ("2.1"): el resto (pozo - comisión) se reparte en
///    partes iguales entre los empatados que tienen boleto en el pozo
///    (si sólo uno tiene boleto, cobra todo). Una yunta que tiene a dos
///    empatados cobra las dos partes. Los centavos que sobran van al
///    caballo de número más bajo, así la suma da siempre el total exacto.
/// </summary>
public static class ServicioResultados
{
    public static ResultadoLiquidacion CargarSport(EstadoGeneral estado, long carreraId, IReadOnlyList<int> puestos, DateTimeOffset ahora, int empateEnPrimero = 0)
    {
        var carrera = estado.BuscarCarrera(carreraId) ?? throw new ErrorDeNegocio("No existe esa carrera.");
        ErrorDeNegocio.SiNo(carrera.Estado != EstadoCarrera.Anulada, $"La carrera {carrera.Numero} está anulada: no se le puede cargar sport.");
        ErrorDeNegocio.SiNo(puestos is { Count: > 0 }, "Cargá por lo menos el caballo ganador.");
        ErrorDeNegocio.SiNo(puestos.Count <= 6, "El sport admite hasta 6 puestos (los empatados cuentan cada uno).");
        ErrorDeNegocio.SiNo(empateEnPrimero == 0 || (empateEnPrimero >= 2 && empateEnPrimero <= puestos.Count),
            "El empate tiene que ser entre 2 o más caballos de los puestos cargados.");
        ErrorDeNegocio.SiNo(puestos.Distinct().Count() == puestos.Count, "Hay un caballo repetido en los puestos.");

        foreach (var numero in puestos)
        {
            var caballo = carrera.BuscarCaballo(numero)
                ?? throw new ErrorDeNegocio($"El caballo {numero} no existe en la carrera {carrera.Numero}.");
            ErrorDeNegocio.SiNo(caballo.EnJuego, $"El caballo {numero} figura como retirado: no puede tener puesto en el sport.");
        }

        // Recargar el sport se permite sólo mientras no se haya pagado
        // nada — si ya salió plata por ventanilla, cambiar el resultado
        // dejaría la caja descuadrada sin dejar rastro.
        var yaPagoAlgo = estado.Boletos.Any(b => b.CarreraId == carreraId && b.Estado == EstadoBoleto.Pagado);
        ErrorDeNegocio.SiNo(!yaPagoAlgo, $"La carrera {carrera.Numero} ya tiene boletos pagados: no se puede volver a cargar el sport.");

        carrera.Puestos = puestos.ToList();
        carrera.EmpateEnPrimero = empateEnPrimero >= 2 ? empateEnPrimero : 0;
        carrera.Estado = EstadoCarrera.ConResultado;
        carrera.ResultadoCargadoEn = ahora;

        var liquidaciones = new List<LiquidacionDeRemate>();
        decimal reintegrado = 0m;

        foreach (var remate in estado.RematesDeLaCarrera(carreraId).Where(r => r.Estado != EstadoRemate.Cancelado).OrderBy(r => r.Numero))
        {
            var liquidacion = LiquidarRemate(estado, carrera, remate, carrera.Puestos, ahora, out var reintegradoEnEstePozo);
            reintegrado += reintegradoEnEstePozo;
            liquidaciones.Add(liquidacion);
        }

        return new ResultadoLiquidacion(carrera, liquidaciones) { ImporteReintegrado = reintegrado };
    }

    private static LiquidacionDeRemate LiquidarRemate(
        EstadoGeneral estado, Carrera carrera, Remate remate, IReadOnlyList<int> puestos, DateTimeOffset ahora, out decimal reintegrado)
    {
        reintegrado = 0m;

        var boletos = estado.BoletosDelRemate(remate.Id)
            .Where(b => b.Estado is EstadoBoleto.Vendido or EstadoBoleto.Reintegro)
            .ToList();

        // 1) Los caballos retirados salen del pozo con reintegro del 100%. Una
        //    yunta sólo se reintegra si LOS DOS caballos están retirados; con
        //    uno solo retirado sigue compitiendo con el otro.
        var enJuego = new List<Boleto>();
        foreach (var boleto in boletos)
        {
            if (boleto.Caballos.All(n => carrera.BuscarCaballo(n) is not { EnJuego: true }))
            {
                Reintegrar(boleto, MotivoReintegro.CaballoRetirado);
                reintegrado += boleto.Importe;
            }
            else enJuego.Add(boleto);
        }

        decimal pozo = 0m, comision = 0m, alGanador = 0m;
        string? boletoGanador = null;

        if (enJuego.Count == 1)
        {
            // 2) Quedó uno solo compitiendo: no hay competencia, se le devuelve todo.
            Reintegrar(enJuego[0], MotivoReintegro.UnicoEnJuego);
            reintegrado += enJuego[0].Importe;
        }
        else if (enJuego.Count > 1)
        {
            // 3) Se paga al boleto del mejor puesto jugado: se recorre el
            //    sport en orden (1°, 2°, ... hasta el último puesto
            //    cargado) y gana el primero que tenga boleto vivo en este
            //    pozo — no hace falta que haya boleto sobre el 1er puesto.
            //    El 1° puede ser un grupo de empatados: se pagan entre todos
            //    los que tengan boleto.
            var grupos = new List<List<int>> { carrera.Ganadores.ToList() };
            grupos.AddRange(puestos.Skip(carrera.HayEmpate ? carrera.EmpateEnPrimero : 1).Select(p => new List<int> { p }));

            var ganadores = new List<Boleto>();
            var grupoGanador = new List<int>();
            foreach (var grupo in grupos)
            {
                ganadores = enJuego.Where(b => grupo.Any(b.Incluye)).ToList();
                if (ganadores.Count > 0) { grupoGanador = grupo; break; }
            }

            if (ganadores.Count == 0)
            {
                // Ninguno de los puestos jugó en este pozo: se devuelve todo.
                foreach (var boleto in enJuego)
                {
                    Reintegrar(boleto, MotivoReintegro.SinGanadorEnElPozo);
                    reintegrado += boleto.Importe;
                }
            }
            else
            {
                // 4) Caso normal.
                pozo = enJuego.Sum(b => b.Importe);
                (comision, alGanador) = Dinero.Repartir(pozo, remate.Retencion);

                foreach (var boleto in enJuego)
                {
                    if (ganadores.Contains(boleto)) continue;
                    boleto.Estado = EstadoBoleto.Perdedor;
                    boleto.ImporteACobrar = 0m;
                    boleto.MotivoReintegro = null;
                }

                // Cada ganador pesa tantas partes como caballos del grupo ganador tenga (una yunta con
                // dos empatados pesa 2). Se reparte en centavos hacia abajo y lo que sobra va al primero.
                var ordenados = ganadores.OrderBy(b => b.NumeroCaballo).ToList();
                var pesos = ordenados.Select(b => grupoGanador.Count(b.Incluye)).ToList();
                var partes = pesos.Select(p => Math.Round(alGanador * p / pesos.Sum(), 2, MidpointRounding.ToZero)).ToList();
                partes[0] += alGanador - partes.Sum();

                for (var i = 0; i < ordenados.Count; i++)
                {
                    ordenados[i].Estado = EstadoBoleto.Ganador;
                    ordenados[i].ImporteACobrar = partes[i];
                    ordenados[i].MotivoReintegro = null;
                }
                boletoGanador = string.Join(", ", ordenados.Select(b => b.Numero));
            }
        }

        remate.Estado = EstadoRemate.Liquidado;
        remate.PozoLiquidado = pozo;
        remate.ComisionHipodromo = comision;
        remate.ImporteAlGanador = alGanador;
        remate.LiquidadoEn = ahora;

        var reintegros = estado.BoletosDelRemate(remate.Id).Count(b => b.Estado == EstadoBoleto.Reintegro);
        return new LiquidacionDeRemate(remate.Id, remate.Numero, pozo, comision, alGanador, boletoGanador, reintegros);
    }

    private static void Reintegrar(Boleto boleto, string motivo)
    {
        boleto.Estado = EstadoBoleto.Reintegro;
        boleto.MotivoReintegro = motivo;
        boleto.ImporteACobrar = boleto.Importe;
    }

    /// <summary>
    /// Borra el sport de una carrera y vuelve todos sus boletos al estado
    /// VENDIDO — sirve para corregir un resultado mal cargado. Sólo se
    /// permite si todavía no se pagó ningún boleto de esa carrera.
    /// </summary>
    public static void BorrarSport(EstadoGeneral estado, long carreraId)
    {
        var carrera = estado.BuscarCarrera(carreraId) ?? throw new ErrorDeNegocio("No existe esa carrera.");
        ErrorDeNegocio.SiNo(carrera.Estado == EstadoCarrera.ConResultado, "Esa carrera todavía no tiene sport cargado.");

        var yaPagoAlgo = estado.Boletos.Any(b => b.CarreraId == carreraId && b.Estado == EstadoBoleto.Pagado);
        ErrorDeNegocio.SiNo(!yaPagoAlgo, $"La carrera {carrera.Numero} ya tiene boletos pagados: no se puede borrar el sport.");

        carrera.Puestos = new List<int>();
        carrera.EmpateEnPrimero = 0;
        carrera.Estado = EstadoCarrera.Programada;
        carrera.ResultadoCargadoEn = null;

        foreach (var remate in estado.RematesDeLaCarrera(carreraId).Where(r => r.Estado == EstadoRemate.Liquidado))
        {
            remate.Estado = EstadoRemate.Vigente;
            remate.PozoLiquidado = remate.ComisionHipodromo = remate.ImporteAlGanador = null;
            remate.LiquidadoEn = null;
        }

        foreach (var boleto in estado.Boletos.Where(b => b.CarreraId == carreraId))
        {
            if (boleto.Estado is EstadoBoleto.Cancelado or EstadoBoleto.Pagado) continue;

            // Un reintegro por caballo retirado no depende del sport: se mantiene.
            if (boleto.Estado == EstadoBoleto.Reintegro && boleto.MotivoReintegro == MotivoReintegro.CaballoRetirado) continue;

            boleto.Estado = EstadoBoleto.Vendido;
            boleto.ImporteACobrar = null;
            boleto.MotivoReintegro = null;
        }
    }
}
