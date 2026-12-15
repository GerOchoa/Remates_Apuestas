using Remates.Tests;

Console.OutputEncoding = System.Text.Encoding.UTF8;
Console.WriteLine("Remates — pruebas automáticas");
Console.WriteLine(new string('=', 60));

TestsDeDominio.Ejecutar();
TestsDeAlmacen.Ejecutar();
TestsDeAlmacenSql.Ejecutar();
TestsDeImpresionTermica.Ejecutar();
TestsDeExportacion.Ejecutar();
TestsDeYuntaYAnulacion.Ejecutar();
TestsDeEmpate.Ejecutar();
TestsDeCajaYAPagar.Ejecutar();
TestsDeAcceso.Ejecutar();
TestsDeMulticasilla.Ejecutar();
TestsDeLicenciaDeEquipo.Ejecutar();

return MiniTest.Resumen();
