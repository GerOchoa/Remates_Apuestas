namespace Remates.Dominio;

/// <summary>
/// Una línea del pozo que se está por grabar: "el caballo tal, a tanto".
/// Con <paramref name="Otros"/> es una YUNTA: de dos a cuatro caballos que
/// compiten a medias, rematados juntos como un solo competidor.
/// </summary>
public sealed record Jugada(int NumeroCaballo, decimal Importe, IReadOnlyList<int>? Otros = null)
{
    public const int MaximoDeCaballosPorYunta = 4;

    /// <summary>Atajo para una yunta de dos caballos.</summary>
    public Jugada(int numeroCaballo, decimal importe, int segundo) : this(numeroCaballo, importe, new[] { segundo }) { }

    /// <summary>Todos los caballos de la jugada, ordenados.</summary>
    public IReadOnlyList<int> Caballos => new[] { NumeroCaballo }.Concat(Otros ?? Array.Empty<int>()).OrderBy(n => n).ToList();
}

public sealed record ResultadoVenta(Remate Remate, IReadOnlyList<Boleto> Boletos)
{
    public decimal Pozo => Boletos.Sum(b => b.Importe);
    public decimal Comision => Dinero.Repartir(Pozo, Remate.Retencion).comision;
    public decimal AlGanador => Dinero.Repartir(Pozo, Remate.Retencion).alGanador;
}

/// <summary>
/// La venta de un remate tipo Calcuta: se arma el pozo completo (un
/// importe por caballo) y se graba TODO junto, en una sola operación —
/// nunca queda un pozo grabado a medias. Cada remate es una ronda
/// independiente y cerrada: en la carrera puede haber muchos, uno
/// detrás de otro, igual que en el sistema anterior.
/// </summary>
public static class ServicioVenta
{
    public static ResultadoVenta GrabarRemate(
        EstadoGeneral estado,
        long carreraId,
        IReadOnlyList<Jugada> jugadas,
        decimal retencion,
        string vendedor,
        DateTimeOffset ahora)
    {
        var carrera = estado.BuscarCarrera(carreraId) ?? throw new ErrorDeNegocio("No existe esa carrera.");
        ErrorDeNegocio.SiNo(carrera.Estado != EstadoCarrera.Anulada,
            $"La carrera {carrera.Numero} está anulada: no se pueden vender remates.");
        ErrorDeNegocio.SiNo(carrera.Estado != EstadoCarrera.ConResultado,
            $"La carrera {carrera.Numero} ya tiene el sport cargado: no se pueden vender más remates.");

        ErrorDeNegocio.SiNo(jugadas is { Count: > 0 }, "Cargá al menos un caballo con su precio antes de grabar el remate.");

        // Una yunta se guarda siempre con el caballo menor primero y los demás ordenados.
        foreach (var j in jugadas)
        {
            var c = j.Caballos;
            ErrorDeNegocio.SiNo(c.Distinct().Count() == c.Count, $"Una yunta necesita caballos distintos (cargaste uno dos veces en {string.Join("+", c)}).");
            ErrorDeNegocio.SiNo(c.Count <= Jugada.MaximoDeCaballosPorYunta, $"Una yunta puede tener hasta {Jugada.MaximoDeCaballosPorYunta} caballos (cargaste {c.Count}).");
        }
        jugadas = jugadas.Select(j => { var c = j.Caballos; return new Jugada(c[0], j.Importe, c.Skip(1).ToList()); }).ToList();

        // Ningún caballo puede estar en dos jugadas del mismo remate (ni suelto y dentro de una yunta).
        var todosLosCaballos = jugadas.SelectMany(j => j.Caballos).ToList();
        ErrorDeNegocio.SiNo(todosLosCaballos.Distinct().Count() == todosLosCaballos.Count,
            "Hay un caballo cargado dos veces en el mismo remate.");
        ErrorDeNegocio.SiNo(retencion >= 0 && retencion <= 1, "La retención tiene que estar entre 0% y 100%.");

        foreach (var jugada in jugadas)
        {
            foreach (var numeroCaballo in jugada.Caballos)
            {
                var caballo = carrera.BuscarCaballo(numeroCaballo)
                    ?? throw new ErrorDeNegocio($"El caballo {numeroCaballo} no existe en la carrera {carrera.Numero}.");
                ErrorDeNegocio.SiNo(caballo.EnJuego, $"El caballo {numeroCaballo} está retirado del juego.");
            }
            ErrorDeNegocio.SiNo(jugada.Importe > 0, $"El precio del caballo {jugada.NumeroCaballo} tiene que ser mayor a cero.");
        }

        var remate = new Remate
        {
            Id = estado.ProximoIdRemate++,
            Numero = estado.ProximoNumeroRemate++,
            CarreraId = carrera.Id,
            Retencion = retencion,
            Estado = EstadoRemate.Vigente,
            Vendedor = vendedor ?? "",
            CreadoEn = ahora,
        };

        var boletos = new List<Boleto>(jugadas.Count);
        foreach (var jugada in jugadas.OrderBy(j => j.NumeroCaballo))
        {
            var caballo = carrera.BuscarCaballo(jugada.NumeroCaballo)!;
            var delGrupo = jugada.Caballos.Select(n => carrera.BuscarCaballo(n)!).ToList();
            var nombre = delGrupo.Count == 1
                ? caballo.Nombre
                : string.Join(" / ", delGrupo.Select(h => h.Nombre).Where(x => !string.IsNullOrWhiteSpace(x)));
            boletos.Add(new Boleto
            {
                Numero = SiguienteNumeroDeBoleto(estado),
                RemateId = remate.Id,
                CarreraId = carrera.Id,
                NumeroCaballo = caballo.Numero,
                OtrosCaballos = delGrupo.Skip(1).Select(h => h.Numero).ToList(),
                NombreCaballo = nombre,
                Importe = Dinero.Redondear(jugada.Importe),
                Retencion = retencion,
                Estado = EstadoBoleto.Vendido,
                Vendedor = remate.Vendedor,
                CreadoEn = ahora,
            });
        }

        // Recién acá se toca el estado: si algo de lo de arriba falló, no
        // quedó nada a medio grabar.
        estado.Remates.Add(remate);
        estado.Boletos.AddRange(boletos);

        return new ResultadoVenta(remate, boletos);
    }

    private static string SiguienteNumeroDeBoleto(EstadoGeneral estado)
    {
        var secuencial = estado.ProximoNumeroBoleto++;
        var codigo = string.IsNullOrWhiteSpace(estado.Configuracion.CodigoJornada) ? "001" : estado.Configuracion.CodigoJornada.Trim();
        return $"{codigo}-{secuencial:000000}";
    }
}
