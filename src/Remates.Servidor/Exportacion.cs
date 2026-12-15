using System.Text;
using Remates.Dominio;

namespace Remates.Servidor;

/// <summary>
/// Exportación a CSV para abrir en Excel: el detalle de boletos de toda
/// una reunión o de una carrera puntual, actual o archivada — la misma
/// jornada y el mismo alcance que ya se eligen en "Reportes", pero como
/// planilla en vez de página para imprimir.
///
/// Formato pensado para Excel en español (Argentina), sin que haga falta
/// tocar ninguna opción de importación:
///   - separador de columna ";" (con separador decimal "," el "," de
///     toda la vida como separador de columna rompería los números)
///   - números con coma decimal, sin separador de miles, así Excel los
///     reconoce como número de una y se pueden sumar en la planilla
///   - con BOM UTF-8 adelante, para que los acentos no salgan
///     corrompidos al abrirlo con doble clic
/// </summary>
public static class Exportacion
{
    private const string Separador = ";";

    public static byte[] BoletosDeReunion(EstadoGeneral estado) =>
        Csv(estado, estado.Boletos.OrderBy(b => b.CreadoEn).ThenBy(b => b.Numero));

    public static byte[] BoletosDeCarrera(EstadoGeneral estado, long carreraId)
    {
        ErrorDeNegocio.SiNo(estado.BuscarCarrera(carreraId) is not null, "No existe esa carrera.");
        return Csv(estado, estado.Boletos.Where(b => b.CarreraId == carreraId).OrderBy(b => b.CreadoEn).ThenBy(b => b.Numero));
    }

    private static byte[] Csv(EstadoGeneral estado, IEnumerable<Boleto> boletos)
    {
        var texto = new StringBuilder();
        texto.Append('﻿'); // BOM: para que Excel detecte UTF-8 solo.

        Fila(texto,
            "Boleto", "Carrera", "Remate", "Caballo N°", "Caballo", "Importe", "Retencion %",
            "Estado", "A cobrar", "Motivo", "Vendedor", "Fecha", "Pagado en", "Pagado por");

        foreach (var b in boletos)
        {
            var carrera = estado.BuscarCarrera(b.CarreraId);
            var remate = estado.BuscarRemate(b.RemateId);

            Fila(texto,
                b.Numero,
                carrera?.Numero.ToString() ?? "",
                remate?.Numero.ToString() ?? "",
                b.EtiquetaCaballo,
                b.NombreCaballo,
                Servidor.Plata.Numero(b.Importe),
                Servidor.Plata.Numero(b.Retencion * 100),
                b.Estado.ToString(),
                b.ImporteACobrar is { } ac ? Servidor.Plata.Numero(ac) : "",
                b.MotivoReintegro ?? "",
                b.Vendedor,
                b.CreadoEn.ToLocalTime().ToString("dd/MM/yyyy HH:mm"),
                b.PagadoEn?.ToLocalTime().ToString("dd/MM/yyyy HH:mm") ?? "",
                b.PagadoPor ?? "");
        }

        return Encoding.UTF8.GetBytes(texto.ToString());
    }

    private static void Fila(StringBuilder texto, params string[] campos)
    {
        texto.AppendJoin(Separador, campos.Select(Escapar));
        texto.Append("\r\n");
    }

    /// <summary>
    /// Entre comillas si el campo trae el separador, comillas o un salto
    /// de línea — las comillas que ya tuviera adentro se duplican, como
    /// pide el formato CSV.
    /// </summary>
    private static string Escapar(string? campo)
    {
        campo ??= "";
        if (campo.IndexOfAny(new[] { ';', '"', '\n', '\r' }) < 0) return campo;
        return "\"" + campo.Replace("\"", "\"\"") + "\"";
    }
}
