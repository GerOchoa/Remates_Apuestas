using Remates.Dominio;
using static Remates.Tests.MiniTest;

namespace Remates.Tests;

/// <summary>
/// Licencia atada a un equipo (archivo ".lic"). Los textos de licencia de
/// abajo son REALES: los generó <c>herramientas/generador_licencias.py</c>
/// con la clave privada de producción, así que esto además prueba que la
/// firma hecha en Python (pura, sin librerías) y la verificación en .NET
/// (ECDsa con la curva nistP256) son compatibles de punta a punta.
/// </summary>
public static class TestsDeLicenciaDeEquipo
{
    private const string Equipo = "ABCD-1234-WXYZ-9999";

    // Generada con: python3 generador_licencias.py nueva --equipo ABCD-1234-WXYZ-9999 --dias 3650
    private const string LicenciaValida =
        """{"v": 1, "equipo": "ABCD-1234-WXYZ-9999", "expira": "2036-11-21", "serie": "a1488990728be256", "firma": "eTBefm/ZCRtuG5m5t3OGICXJ6DqyDFLI51Fn7QJC1GrBIpaiBPQwt/UsNLIyx8d6D5h6nqfJXa2ckICBkBb8+g=="}""";

    // Mismo equipo, pero con fecha de vencimiento ya pasada (01/01/2020).
    private const string LicenciaVencida =
        """{"v": 1, "equipo": "ABCD-1234-WXYZ-9999", "expira": "2020-01-01", "serie": "d8c299bea0ff96cd", "firma": "lPTuUZ9Yqc5gi9b0Kdx8/J9HyUcnp9MlmLI2NIk5W5hCU4E2DuINdCjW0qdpOioBuJNQYXkshRTtsm+3LsUIlQ=="}""";

    // Firmada para OTRO equipo ("ZZZZ-0000-0000-0000").
    private const string LicenciaDeOtroEquipo =
        """{"v": 1, "equipo": "ZZZZ-0000-0000-0000", "expira": "2036-11-21", "serie": "b7609736f6b91463", "firma": "6KjKLGaQxbdqD9XlFL3PJ8a+IiegwP2zb2OrqLwnsx51hqugPdL8+JC/Db2kC+nr3g52/2dfCUZLYWEC2erksg=="}""";

    public static void Ejecutar()
    {
        Grupo("Licencia atada a un equipo (.lic)");

        Caso("Una licencia real (firmada en Python) y para este equipo es válida y vigente", () =>
        {
            var r = LicenciaDeEquipo.Validar(LicenciaValida, Equipo);
            IsTrue(r.Valido);
            IsTrue(r.EquipoCoincide);
            IsTrue(r.Vigente);
            AreEqual(new DateOnly(2036, 11, 21), r.Expira);
        });

        Caso("El ID de equipo se compara sin importar mayúsculas/minúsculas ni espacios de más", () =>
        {
            IsTrue(LicenciaDeEquipo.Validar(LicenciaValida, "  abcd-1234-wxyz-9999  ").Vigente);
        });

        Caso("Una licencia vencida es válida en su firma pero no vigente, y dice cuándo venció", () =>
        {
            var r = LicenciaDeEquipo.Validar(LicenciaVencida, Equipo);
            IsTrue(r.Valido);
            IsTrue(r.EquipoCoincide);
            IsFalse(r.Vigente);
            IsTrue(r.Mensaje.Contains("venció"), r.Mensaje);
        });

        Caso("Una licencia firmada para OTRO equipo no sirve en este, aunque la firma sea correcta", () =>
        {
            var r = LicenciaDeEquipo.Validar(LicenciaDeOtroEquipo, Equipo);
            IsTrue(r.Valido, "la firma es correcta");
            IsFalse(r.EquipoCoincide);
            IsFalse(r.Vigente);
            IsTrue(r.Mensaje.Contains("otro equipo"), r.Mensaje);
        });

        Caso("Tocar un solo campo (sin volver a firmar) invalida la licencia", () =>
        {
            var alterada = LicenciaValida.Replace("\"2036-11-21\"", "\"2099-01-01\"");
            IsFalse(LicenciaDeEquipo.Validar(alterada, Equipo).Valido);
        });

        Caso("Un archivo que no es JSON, o le falta algún campo, se rechaza sin tirar excepción", () =>
        {
            IsFalse(LicenciaDeEquipo.Validar("esto no es json", Equipo).Valido);
            IsFalse(LicenciaDeEquipo.Validar("", Equipo).Valido);
            IsFalse(LicenciaDeEquipo.Validar(null, Equipo).Valido);
            IsFalse(LicenciaDeEquipo.Validar("{\"v\":1,\"equipo\":\"X\"}", Equipo).Valido, "le faltan expira/serie/firma");
            IsFalse(LicenciaDeEquipo.Validar("{\"v\":1,\"equipo\":\"X\",\"expira\":\"2030-01-01\",\"serie\":\"a\",\"firma\":\"no-es-base64!!\"}", Equipo).Valido);
        });

        Caso("EsFormato distingue un archivo de licencia (JSON) de un código corto de la forma anterior", () =>
        {
            IsTrue(LicenciaDeEquipo.EsFormato(LicenciaValida));
            IsTrue(LicenciaDeEquipo.EsFormato("  " + LicenciaValida));
            IsFalse(LicenciaDeEquipo.EsFormato("04QW-0CA4-ABCDE"));
            IsFalse(LicenciaDeEquipo.EsFormato(""));
        });
    }
}
