namespace Remates.Dominio;

/// <summary>Lo que la pagadora necesita saber antes de abrir la caja.</summary>
public sealed record ConsultaDePago(Boleto Boleto, bool Cobra, decimal Importe, string Explicacion);

public static class ServicioPagos
{
    public static ConsultaDePago Consultar(EstadoGeneral estado, string numeroBoleto)
    {
        var boleto = estado.BuscarBoleto(numeroBoleto)
            ?? throw new ErrorDeNegocio($"No existe el boleto {numeroBoleto}.");

        return boleto.Estado switch
        {
            EstadoBoleto.Vendido => new ConsultaDePago(boleto, false, 0m,
                "Todavía no se cargó el sport de esta carrera: no se puede pagar."),
            EstadoBoleto.Perdedor => new ConsultaDePago(boleto, false, 0m, "No ganó."),
            EstadoBoleto.Cancelado => new ConsultaDePago(boleto, false, 0m,
                $"Boleto CANCELADO. {boleto.CanceladoMotivo}"),
            EstadoBoleto.Pagado => new ConsultaDePago(boleto, false, boleto.ImporteACobrar ?? 0m,
                $"YA FUE PAGADO el {boleto.PagadoEn:dd/MM/yyyy HH:mm} por {boleto.PagadoPor}."),
            EstadoBoleto.Ganador => new ConsultaDePago(boleto, true, boleto.ImporteACobrar ?? 0m, "GANADOR."),
            EstadoBoleto.Reintegro => new ConsultaDePago(boleto, true, boleto.ImporteACobrar ?? 0m,
                $"REINTEGRO 100% — {boleto.MotivoReintegro}."),
            _ => new ConsultaDePago(boleto, false, 0m, "Estado desconocido.")
        };
    }

    /// <summary>
    /// Paga el boleto. Es el único lugar donde sale plata, así que es
    /// también el candado principal: un boleto sólo pasa a PAGADO una
    /// vez, y nunca desde CANCELADO. La llamada corre bajo el candado
    /// global del servidor, con lo cual dos ventanillas no pueden pagar
    /// el mismo boleto a la vez.
    /// </summary>
    public static Boleto Pagar(EstadoGeneral estado, string numeroBoleto, string pagadoPor, DateTimeOffset ahora)
    {
        var consulta = Consultar(estado, numeroBoleto);
        var boleto = consulta.Boleto;

        ErrorDeNegocio.SiNo(boleto.Estado != EstadoBoleto.Pagado,
            $"El boleto {boleto.Numero} YA FUE PAGADO el {boleto.PagadoEn:dd/MM/yyyy HH:mm} por {boleto.PagadoPor}.");
        ErrorDeNegocio.SiNo(boleto.Estado != EstadoBoleto.Cancelado, $"El boleto {boleto.Numero} está cancelado: no se paga.");
        ErrorDeNegocio.SiNo(consulta.Cobra, $"El boleto {boleto.Numero} no cobra: {consulta.Explicacion}");
        ErrorDeNegocio.SiNo(consulta.Importe > 0, $"El boleto {boleto.Numero} no tiene importe a cobrar.");

        boleto.Estado = EstadoBoleto.Pagado;
        boleto.PagadoEn = ahora;
        boleto.PagadoPor = string.IsNullOrWhiteSpace(pagadoPor) ? "Pagadora" : pagadoPor.Trim();
        return boleto;
    }

    /// <summary>
    /// Cobro conjunto: paga varios boletos juntos (alguien que compró varios
    /// remates y cobra todo de una). Primero se valida que TODOS se puedan
    /// pagar y recién ahí se paga: o salen todos o no sale ninguno.
    /// </summary>
    public static List<Boleto> PagarVarios(EstadoGeneral estado, IReadOnlyList<string> numeros, string pagadoPor, DateTimeOffset ahora)
    {
        var lista = numeros.Select(n => (n ?? "").Trim()).Where(n => n.Length > 0).ToList();
        ErrorDeNegocio.SiNo(lista.Count > 0, "No hay boletos para pagar.");
        ErrorDeNegocio.SiNo(lista.Distinct(StringComparer.OrdinalIgnoreCase).Count() == lista.Count, "Hay un boleto repetido en el cobro.");

        foreach (var numero in lista)
        {
            var consulta = Consultar(estado, numero);
            ErrorDeNegocio.SiNo(consulta.Cobra && consulta.Importe > 0,
                $"El boleto {consulta.Boleto.Numero} no se puede pagar: {consulta.Explicacion}");
        }

        return lista.Select(n => Pagar(estado, n, pagadoPor, ahora)).ToList();
    }
}
