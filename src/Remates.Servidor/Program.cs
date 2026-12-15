using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Serialization;
using Remates.Almacen;
using Remates.Dominio;
using Remates.Servidor;

var puerto = LeerPuerto(args);
var abrirNavegador = !args.Contains("--sin-navegador");
var carpetaDatos = LeerCarpetaDatos(args);

// Único lugar donde se elige dónde se guardan los datos: archivos JSON por
// reunión (--almacen=archivos) o una base SQLite (por defecto).
IAlmacen almacen = CrearAlmacen(args, carpetaDatos);
// Al cerrar una reunión (reiniciar para una jornada nueva) se guardan junto a ella sus reportes, tal cual salieron.
almacen.ReportesAlCerrar = estado => ReportesDeLaJornada(estado, DateTime.Now);
var licencia = new AlmacenDeLicencia(carpetaDatos);
var idDeEquipo = IdDeEquipo.Obtener(carpetaDatos);
var accesos = new AlmacenDeAccesos(carpetaDatos);
var sesiones = new SesionesDeAcceso();
// Sólo para probar: trata a TODOS como si se conectaran por red (nadie es "local").
var todosPorRed = args.Contains("--tratar-todo-como-red");
const string CookieDeAcceso = "remates_acceso";

// El content root (de donde cuelga wwwroot) se fija de forma explicita, no
// al directorio desde el que se lo haya invocado. Sin esto, "dotnet run
// --project src\Remates.Servidor" ejecutado desde la raiz del repo (como
// hace iniciar.bat) deja el content root en la raiz y ASP.NET Core no
// encuentra wwwroot: la pantalla queda en blanco con 404.
var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = args,
    ContentRootPath = ResolverRaizDeContenido(),
});
builder.Logging.ClearProviders();
builder.Logging.AddSimpleConsole(o => { o.SingleLine = true; o.TimestampFormat = "HH:mm:ss "; });
builder.Services.ConfigureHttpJsonOptions(opciones =>
{
    opciones.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
    opciones.SerializerOptions.Converters.Add(new JsonStringEnumConverter());
    opciones.SerializerOptions.Converters.Add(new ConvertidorDeFecha());
    opciones.SerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull;
});
builder.WebHost.UseUrls($"http://0.0.0.0:{puerto}");

var app = builder.Build();

// Todo error de negocio sale como 400 con el mensaje en castellano, para
// que la pantalla siempre tenga algo claro que mostrarle al operador.
app.Use(async (contexto, siguiente) =>
{
    try
    {
        await siguiente();
    }
    catch (ErrorDeNegocio ex)
    {
        contexto.Response.StatusCode = StatusCodes.Status400BadRequest;
        await contexto.Response.WriteAsJsonAsync(new { error = ex.Message });
    }
    catch (Exception ex)
    {
        contexto.Response.StatusCode = StatusCodes.Status500InternalServerError;
        await contexto.Response.WriteAsJsonAsync(new { error = "Error inesperado: " + ex.Message });
    }
});

// Quién es quien llama y qué puede hacer. La PC donde corre el sistema
// (loopback, o su propia dirección de red) es Administrador. Los demás son
// Pagadora (sólo esa pestaña) salvo que hayan entrado con el código de otro
// rol; si la pagadora tiene código, sin él no se ve nada.
app.Use(async (contexto, siguiente) =>
{
    var acceso = await ResolverAccesoAsync(contexto);
    contexto.Items["rol"] = acceso.Rol;
    contexto.Items["casilla"] = acceso.Casilla;
    var ruta = contexto.Request.Path;
    if (ruta.StartsWithSegments("/api") && !Permisos.Permite(acceso.Rol, contexto.Request.Method, ruta.Value ?? ""))
    {
        contexto.Response.StatusCode = StatusCodes.Status403Forbidden;
        await contexto.Response.WriteAsJsonAsync(new
        {
            error = acceso.Rol == Rol.Ninguno
                ? "Hace falta el código de acceso para usar el sistema desde esta terminal."
                : "Tu acceso (" + Permisos.Nombre(acceso.Rol) + ") no permite esto. Entrá con el código de otro rol.",
            sinPermiso = true,
            rol = Permisos.Nombre(acceso.Rol)
        });
        return;
    }
    await siguiente();
});

// Código de uso: mientras no haya uno cargado y vigente, toda la API
// queda bloqueada (menos "/api/licencia", que es justamente la que
// permite consultar el estado y cargar un código). La pantalla nunca
// se sirve bloqueada: app.js es el que, al no poder cargar nada de la
// API, muestra la pantalla de activación en su lugar.
app.Use(async (contexto, siguiente) =>
{
    var ruta = contexto.Request.Path;
    if (ruta.StartsWithSegments("/api") && !ruta.StartsWithSegments("/api/licencia") && !ruta.StartsWithSegments("/api/acceso"))
    {
        var guardado = await licencia.LeerCodigoAsync();
        var estado = EvaluarLicencia(guardado, idDeEquipo);
        if (!estado.Vigente)
        {
            contexto.Response.StatusCode = StatusCodes.Status403Forbidden;
            await contexto.Response.WriteAsJsonAsync(new
            {
                error = estado.Mensaje ?? "Hace falta un código de uso o una licencia vigente para usar el sistema.",
                codigoDeUso = true
            });
            return;
        }
    }
    await siguiente();
});

app.UseDefaultFiles();
app.UseStaticFiles();

var api = app.MapGroup("/api");

// ------------------------------------------------------------- licencia
// A propósito NO hay ningún endpoint para generar códigos: eso lo hace
// sólo la herramienta aparte "Remates.GeneradorDeCodigos", que no se
// distribuye con el sistema.
api.MapGet("/licencia", async () =>
{
    var guardado = await licencia.LeerCodigoAsync();
    if (string.IsNullOrWhiteSpace(guardado))
        return Results.Json(new { hayCodigo = false, vigente = false, multicasilla = false, idDeEquipo, mensaje = "Hace falta un código de uso o un archivo de licencia para empezar." });

    var estado = EvaluarLicencia(guardado, idDeEquipo);
    return Results.Json(new
    {
        hayCodigo = true,
        tipo = estado.Tipo,
        valido = estado.Valido,
        vigente = estado.Vigente,
        multicasilla = estado.Multicasilla,
        expira = estado.Expira,
        idDeEquipo,
        mensaje = estado.Mensaje
    });
});

api.MapPost("/licencia", async (LicenciaEntrante entrante) =>
{
    // Archivo de licencia (".lic", atado a este equipo): formato nuevo, el que se usa para
    // distribuir a clientes con la aplicación ofuscada.
    if (!string.IsNullOrWhiteSpace(entrante.Lic))
    {
        var texto = entrante.Lic.Trim();
        var resultado = LicenciaDeEquipo.Validar(texto, idDeEquipo);
        ErrorDeNegocio.SiNo(resultado.Valido, resultado.Mensaje);
        ErrorDeNegocio.SiNo(resultado.EquipoCoincide, resultado.Mensaje);
        ErrorDeNegocio.SiNo(resultado.Vigente, resultado.Mensaje);
        await licencia.GuardarCodigoAsync(texto);
        return Results.Json(new { mensaje = resultado.Mensaje, expira = resultado.Expira, multicasilla = resultado.Habilita("multicasilla") });
    }

    // Código corto (formato anterior): se mantiene por compatibilidad con instalaciones ya activadas así.
    // Nunca trae características extra: multicasilla siempre apagado.
    var resultadoCodigo = CodigoDeUso.Validar(entrante.Codigo);
    ErrorDeNegocio.SiNo(resultadoCodigo.Valido, resultadoCodigo.Mensaje);
    ErrorDeNegocio.SiNo(resultadoCodigo.Vigente, resultadoCodigo.Mensaje);

    // De un solo uso: la serie de un código ya activado no se acepta de nuevo.
    var activado = await licencia.ActivarAsync((entrante.Codigo ?? "").Trim(), resultadoCodigo.Serie!);
    ErrorDeNegocio.SiNo(activado, "Este código ya fue utilizado. Pedí uno nuevo.");
    return Results.Json(new { mensaje = resultadoCodigo.Mensaje, expira = resultadoCodigo.Expira, multicasilla = false });
});

// ---------------------------------------------------------------- acceso
// Qué rol tiene quien llama y qué pestañas le tocan; entrar con un código
// de rol (desde otra terminal) y salir. Los códigos los define el
// administrador en Configuración y se guardan aparte (datos/accesos.json).
api.MapGet("/acceso", async (HttpContext contexto) =>
{
    var rol = (Rol)contexto.Items["rol"]!;
    var casilla = contexto.Items["casilla"] as string;
    var codigos = await accesos.LeerAsync();
    return Results.Json(new
    {
        rol = Permisos.Nombre(rol),
        casilla,
        local = EsLocal(contexto),
        pestanas = Permisos.Pestanas(rol),
        puedeIngresarCodigo = !EsLocal(contexto) && (!string.IsNullOrWhiteSpace(codigos.Administrador) || !string.IsNullOrWhiteSpace(codigos.Jerarquico) || codigos.Vendedores.Count > 0 || codigos.Pagadoras.Count > 0)
    });
});

api.MapPost("/acceso", async (HttpContext contexto, AccesoEntrante entrante) =>
{
    if (EsLocal(contexto)) return Results.Json(new { rol = "administrador", mensaje = "Esta PC ya tiene acceso total." });

    var acceso = Permisos.Resolver(await accesos.LeerAsync(), entrante.Codigo);
    if (acceso is null)
    {
        await Task.Delay(800);   // frena el probar códigos a lo bruto
        throw new ErrorDeNegocio("Código incorrecto.");
    }

    sesiones.Cerrar(contexto.Request.Cookies[CookieDeAcceso]);
    var token = sesiones.Crear(acceso);
    contexto.Response.Cookies.Append(CookieDeAcceso, token, new CookieOptions { HttpOnly = true, SameSite = SameSiteMode.Strict, Path = "/" });
    return Results.Json(new { rol = Permisos.Nombre(acceso.Rol), casilla = acceso.Casilla, pestanas = Permisos.Pestanas(acceso.Rol) });
});

api.MapPost("/acceso/salir", (HttpContext contexto) =>
{
    sesiones.Cerrar(contexto.Request.Cookies[CookieDeAcceso]);
    contexto.Response.Cookies.Delete(CookieDeAcceso);
    return Results.Json(new { mensaje = "Saliste." });
});

// Sólo el administrador (lo garantiza el filtro de arriba).
api.MapGet("/acceso/codigos", async () => await accesos.LeerAsync());

api.MapPut("/acceso/codigos", async (CodigosDeAcceso nuevos) =>
{
    string? Limpio(string? t) => string.IsNullOrWhiteSpace(t) ? null : t.Trim();
    var vendedores = (nuevos.Vendedores ?? new List<CodigoDeCasilla>())
        .Select(v => new CodigoDeCasilla { Casilla = (v.Casilla ?? "").Trim(), Codigo = (v.Codigo ?? "").Trim() })
        .Where(v => v.Codigo.Length > 0)
        .ToList();
    // A diferencia del vendedor, la casilla de una pagadora es OPCIONAL: en
    // blanco sigue viendo/cobrando los boletos de todas (como siempre).
    var pagadoras = (nuevos.Pagadoras ?? new List<CodigoDeCasilla>())
        .Select(p => new CodigoDeCasilla { Casilla = (p.Casilla ?? "").Trim(), Codigo = (p.Codigo ?? "").Trim() })
        .Where(p => p.Codigo.Length > 0)
        .ToList();
    var codigos = new CodigosDeAcceso
    {
        Administrador = Limpio(nuevos.Administrador),
        Jerarquico = Limpio(nuevos.Jerarquico),
        Vendedores = vendedores,
        Pagadoras = pagadoras,
    };

    ErrorDeNegocio.SiNo(vendedores.All(v => v.Casilla.Length > 0), "Cada código de vendedor tiene que indicar su casilla.");
    var todos = new[] { codigos.Administrador, codigos.Jerarquico }.Where(c => c is not null).Select(c => c!)
        .Concat(vendedores.Select(v => v.Codigo)).Concat(pagadoras.Select(p => p.Codigo)).ToList();
    ErrorDeNegocio.SiNo(todos.All(c => c.Length >= 4), "Cada código tiene que tener al menos 4 caracteres.");
    ErrorDeNegocio.SiNo(todos.Distinct(StringComparer.Ordinal).Count() == todos.Count, "Los códigos tienen que ser todos diferentes entre sí.");

    await accesos.GuardarAsync(codigos);
    sesiones.CerrarTodas();
    return Results.Json(new { mensaje = "Códigos de acceso guardados. Quienes estaban conectados por red tienen que volver a entrar." });
});

// ---------------------------------------------------------------- estado
api.MapGet("/estado", async () => await almacen.LeerAsync(Vistas.Panorama));

// --------------------------------------------------------- configuración
api.MapGet("/configuracion", async () => await almacen.LeerAsync(e => e.Configuracion));

api.MapPut("/configuracion", async (Configuracion nueva) =>
    Results.Json(await almacen.EscribirAsync("CONFIGURACION", estado =>
    {
        ErrorDeNegocio.SiNo(!string.IsNullOrWhiteSpace(nueva.Hipodromo), "Poné el nombre del hipódromo.");
        ErrorDeNegocio.SiNo(!string.IsNullOrWhiteSpace(nueva.CodigoJornada), "Poné el código de jornada (es el prefijo del número de boleto).");
        ErrorDeNegocio.SiNo(nueva.RetencionPorDefecto is >= 0 and <= 1, "La retención tiene que estar entre 0% y 100%.");
        ErrorDeNegocio.SiNo(nueva.PorcentajeRematador is >= 0 and <= 1, "El porcentaje del rematador tiene que estar entre 0% y 100%.");

        estado.Configuracion.Hipodromo = nueva.Hipodromo.Trim();
        estado.Configuracion.CodigoJornada = nueva.CodigoJornada.Trim();
        estado.Configuracion.Fecha = nueva.Fecha;
        estado.Configuracion.RetencionPorDefecto = nueva.RetencionPorDefecto;
        estado.Configuracion.PorcentajeRematador = nueva.PorcentajeRematador;
        estado.Configuracion.NombreVendedor = string.IsNullOrWhiteSpace(nueva.NombreVendedor) ? "Vendedor 1" : nueva.NombreVendedor.Trim();
        estado.Configuracion.Fichas = (nueva.Fichas ?? new List<decimal>())
            .Where(f => f > 0).Distinct().OrderBy(f => f).ToList();
        estado.Configuracion.TextoLegal = string.IsNullOrWhiteSpace(nueva.TextoLegal) ? null : nueva.TextoLegal.Trim();
        return estado.Configuracion;
    })));

// Impresión térmica por caja/vendedor: aparte del resto de la
// configuración porque es un formulario propio en la pantalla. Son las
// impresoras GLOBALES (por defecto): las usa cualquier casilla que no
// tenga las suyas propias en el catálogo de abajo.
api.MapPut("/configuracion/impresoras-por-caja", async (ImpresorasPorCajaEntrante nueva) =>
    Results.Json(await almacen.EscribirAsync("CONFIGURACION_IMPRESORAS_POR_CAJA", estado =>
    {
        ErrorDeNegocio.SiNo(nueva.ImpresoraDeEmergencia is null or >= 1 and <= ImpresionPorCaja.CantidadDeCajas,
            "La impresora de emergencia tiene que ser la caja 1, 2 ó 3 (o ninguna).");

        estado.Configuracion.ImpresoraCaja1 = Vacio(nueva.ImpresoraCaja1);
        estado.Configuracion.ImpresoraCaja2 = Vacio(nueva.ImpresoraCaja2);
        estado.Configuracion.ImpresoraCaja3 = Vacio(nueva.ImpresoraCaja3);
        estado.Configuracion.ImpresoraDeEmergencia = nueva.ImpresoraDeEmergencia;
        return estado.Configuracion;

        static string? Vacio(string? texto) => string.IsNullOrWhiteSpace(texto) ? null : texto.Trim();
    })));

// Catálogo de casillas (puestos) para operar multicasilla: reemplaza la
// lista entera de una — es más simple que un CRUD por casilla y alcanza
// porque son pocas y se tocan poco.
api.MapPut("/configuracion/casillas", async (List<CasillaEntrante> nuevas) =>
    Results.Json(await almacen.EscribirAsync("CONFIGURACION_CASILLAS", estado =>
    {
        static string? Vacio(string? texto) => string.IsNullOrWhiteSpace(texto) ? null : texto.Trim();

        var casillas = nuevas.Select(c => new Casilla
        {
            Nombre = (c.Nombre ?? "").Trim(),
            RetencionPorDefecto = c.RetencionPorDefecto,
            ImpresoraCaja1 = Vacio(c.ImpresoraCaja1),
            ImpresoraCaja2 = Vacio(c.ImpresoraCaja2),
            ImpresoraCaja3 = Vacio(c.ImpresoraCaja3),
            ImpresoraDeEmergencia = c.ImpresoraDeEmergencia,
        }).ToList();

        ErrorDeNegocio.SiNo(casillas.All(c => c.Nombre.Length > 0), "Cada casilla necesita un nombre.");
        ErrorDeNegocio.SiNo(casillas.Select(c => c.Nombre).Distinct(StringComparer.Ordinal).Count() == casillas.Count,
            "No puede haber dos casillas con el mismo nombre.");
        ErrorDeNegocio.SiNo(casillas.All(c => c.RetencionPorDefecto is null or (>= 0 and <= 1)),
            "La retención de cada casilla tiene que estar entre 0% y 100%.");
        ErrorDeNegocio.SiNo(casillas.All(c => c.ImpresoraDeEmergencia is null or >= 1 and <= ImpresionPorCaja.CantidadDeCajas),
            "La impresora de emergencia de cada casilla tiene que ser la caja 1, 2 ó 3 (o ninguna).");

        estado.Configuracion.Casillas = casillas;
        return estado.Configuracion;
    })));

// -------------------------------------------------------------- carreras
api.MapGet("/carreras", async () => await almacen.LeerAsync(e => Vistas.Carreras(e)));

api.MapGet("/carreras/{id:long}", async (long id) =>
    await almacen.LeerAsync(e => Vistas.Carrera(e, id)));

api.MapPost("/carreras", async (CarreraEntrante entrante) =>
    Results.Json(await almacen.EscribirAsync("ALTA_CARRERA", estado =>
    {
        var carrera = ServicioCarreras.Crear(estado, entrante.Numero, entrante.Nombre ?? "", entrante.ACaballos());
        return Vistas.Carrera(estado, carrera.Id);
    })));

api.MapPut("/carreras/{id:long}", async (long id, CarreraEntrante entrante) =>
    Results.Json(await almacen.EscribirAsync("EDITA_CARRERA", estado =>
    {
        var carrera = ServicioCarreras.Editar(estado, id, entrante.Numero, entrante.Nombre ?? "", entrante.ACaballos());
        return Vistas.Carrera(estado, carrera.Id);
    })));

api.MapDelete("/carreras/{id:long}", async (long id) =>
    Results.Json(await almacen.EscribirAsync("BORRA_CARRERA", estado =>
    {
        ServicioCarreras.Borrar(estado, id);
        return new { ok = true };
    })));

api.MapPost("/carreras/{id:long}/caballos/{numero:int}/retirar", async (long id, int numero) =>
    Results.Json(await almacen.EscribirAsync("RETIRA_CABALLO", estado =>
    {
        var reintegrados = ServicioCarreras.Retirar(estado, id, numero, DateTimeOffset.Now);
        return new
        {
            mensaje = reintegrados.Count == 0
                ? $"Caballo {numero} retirado del juego. No tenía boletos vendidos."
                : $"Caballo {numero} retirado. Se reintegró el 100% (sin comisión) de {reintegrados.Count} boleto(s): {string.Join(", ", reintegrados.Select(b => b.Numero))}.",
            boletos = reintegrados.Select(Vistas.Boleto).ToList(),
            carrera = Vistas.Carrera(estado, id)
        };
    })));

api.MapPost("/carreras/{id:long}/caballos/{numero:int}/reingresar", async (long id, int numero) =>
    Results.Json(await almacen.EscribirAsync("REINGRESA_CABALLO", estado =>
    {
        var restituidos = ServicioCarreras.Reingresar(estado, id, numero);
        return new
        {
            mensaje = restituidos.Count == 0
                ? $"Caballo {numero} vuelve a estar en juego."
                : $"Caballo {numero} vuelve a estar en juego. Se deshizo el reintegro de {restituidos.Count} boleto(s): {string.Join(", ", restituidos.Select(b => b.Numero))}.",
            boletos = restituidos.Select(Vistas.Boleto).ToList(),
            carrera = Vistas.Carrera(estado, id)
        };
    })));

api.MapPut("/carreras/{id:long}/retencion", async (long id, RetencionDeCarreraEntrante entrante) =>
    Results.Json(await almacen.EscribirAsync("RETENCION_DE_CARRERA", estado =>
    {
        var cambiados = ServicioCarreras.ConfigurarRetencion(estado, id, entrante.Retencion, entrante.AplicarATodos);
        var carrera = estado.BuscarCarrera(id)!;
        var texto = entrante.Retencion is { } r ? Plata.Porcentaje(r) : "la de la configuración";
        return new
        {
            mensaje = entrante.AplicarATodos
                ? $"Retención de la carrera {carrera.Numero}: {texto}. Se aplicó a {cambiados} remate(s) ya vendidos y a los nuevos."
                : $"Retención de la carrera {carrera.Numero}: {texto} para los remates nuevos.",
            rematesActualizados = cambiados,
            carrera = Vistas.Carrera(estado, id)
        };
    })));

api.MapPut("/carreras/{id:long}/porcentaje-rematador", async (long id, PorcentajeRematadorEntrante entrante) =>
    Results.Json(await almacen.EscribirAsync("PORCENTAJE_REMATADOR_DE_CARRERA", estado =>
    {
        var carrera = ServicioCarreras.ConfigurarPorcentajeRematador(estado, id, entrante.Porcentaje);
        var texto = entrante.Porcentaje is { } p ? Plata.Porcentaje(p) : "el global de la configuración";
        return new
        {
            mensaje = $"Comisión del rematador para la carrera {carrera.Numero}: {texto}.",
            carrera = Vistas.Carrera(estado, id)
        };
    })));

api.MapPost("/carreras/{id:long}/anular", async (long id, MotivoEntrante entrante) =>
    Results.Json(await almacen.EscribirAsync("ANULA_CARRERA", estado =>
    {
        var carrera = ServicioCorrecciones.AnularCarrera(estado, id, entrante.Motivo, DateTimeOffset.Now);
        var aDevolver = estado.Boletos.Where(b => b.CarreraId == id && b.Estado == EstadoBoleto.Reintegro).ToList();
        return new
        {
            mensaje = $"Carrera {carrera.Numero} ANULADA. {aDevolver.Count} boleto(s) a reintegrar por {Plata.Pesos(aDevolver.Sum(b => b.ImporteACobrar ?? 0m))} (lo apostado).",
            boletosAReintegrar = aDevolver.Count,
            importeAReintegrar = aDevolver.Sum(b => b.ImporteACobrar ?? 0m),
            carrera = Vistas.Carrera(estado, id)
        };
    })));

api.MapPost("/carreras/{id:long}/deshacer-anulacion", async (long id) =>
    Results.Json(await almacen.EscribirAsync("DESHACE_ANULACION_CARRERA", estado =>
    {
        var carrera = ServicioCorrecciones.DeshacerAnulacionDeCarrera(estado, id);
        return new
        {
            mensaje = $"Se deshizo la anulación de la carrera {carrera.Numero}: los boletos volvieron a estado VENDIDO.",
            carrera = Vistas.Carrera(estado, id)
        };
    })));

// ----------------------------------------------------------------- sport
api.MapPost("/carreras/{id:long}/sport", async (long id, SportEntrante entrante) =>
    Results.Json(await almacen.EscribirAsync("CARGA_SPORT", estado =>
    {
        var liquidacion = ServicioResultados.CargarSport(estado, id, entrante.Puestos ?? new List<int>(), DateTimeOffset.Now, entrante.EmpateEnPrimero ?? 0);
        return new
        {
            mensaje = $"Sport cargado. Se liquidaron {liquidacion.Remates.Count} pozo(s).",
            totalPozos = liquidacion.TotalPozos,
            totalComision = liquidacion.TotalComision,
            totalAPagar = liquidacion.TotalAPagar,
            reintegrado = liquidacion.ImporteReintegrado,
            remates = liquidacion.Remates,
            carrera = Vistas.Carrera(estado, id)
        };
    })));

api.MapDelete("/carreras/{id:long}/sport", async (long id) =>
    Results.Json(await almacen.EscribirAsync("BORRA_SPORT", estado =>
    {
        ServicioResultados.BorrarSport(estado, id);
        return new { mensaje = "Se borró el sport: los boletos volvieron a estado VENDIDO.", carrera = Vistas.Carrera(estado, id) };
    })));

// --------------------------------------------------------------- remates
api.MapGet("/remates", async (HttpContext contexto, long? carreraId) =>
{
    var casillaDeSesion = contexto.Items["casilla"] as string;
    var remates = await almacen.LeerAsync(e => Vistas.Remates(e, carreraId));
    if (!string.IsNullOrWhiteSpace(casillaDeSesion)) remates = remates.Where(r => r.Vendedor == casillaDeSesion).ToList();
    return remates;
});

api.MapPost("/remates", async (HttpContext contexto, RemateEntrante entrante) =>
    Results.Json(await almacen.EscribirAsync("VENDE_REMATE", estado =>
    {
        var jugadas = (entrante.Jugadas ?? new List<JugadaEntrante>())
            .Select(j => new Jugada(j.NumeroCaballo, j.Importe, (j.Otros ?? new List<int>()).Concat(j.NumeroCaballo2 is { } n2 ? new[] { n2 } : Array.Empty<int>()).ToList()))
            .ToList();

        // Si la sesión es de un Vendedor (entró con el código de una casilla puntual),
        // la casilla es SIEMPRE la de su código — no lo que mande la pantalla.
        var casillaDeSesion = contexto.Items["casilla"] as string;
        var vendedor = !string.IsNullOrWhiteSpace(casillaDeSesion)
            ? casillaDeSesion!
            : string.IsNullOrWhiteSpace(entrante.Vendedor) ? estado.Configuracion.NombreVendedor : entrante.Vendedor!;
        var casilla = estado.Configuracion.Casillas.FirstOrDefault(c => c.Nombre == vendedor);
        var retencion = entrante.Retencion
            ?? estado.BuscarCarrera(entrante.CarreraId)?.Retencion
            ?? casilla?.RetencionPorDefecto
            ?? estado.Configuracion.RetencionPorDefecto;

        var venta = ServicioVenta.GrabarRemate(estado, entrante.CarreraId, jugadas, retencion, vendedor, DateTimeOffset.Now);

        return new
        {
            mensaje = $"Remate {venta.Remate.Numero} grabado: {venta.Boletos.Count} boletos, pozo {Plata.Pesos(venta.Pozo)}.",
            remate = Vistas.Remate(estado, venta.Remate),
            boletos = venta.Boletos.Select(Vistas.Boleto).ToList(),
            pozo = venta.Pozo,
            comision = venta.Comision,
            alGanador = venta.AlGanador,
            carrera = Vistas.Carrera(estado, entrante.CarreraId)
        };
    }, r => new { remate = r.remate.Numero, pozo = r.pozo, boletos = r.boletos.Count })));

api.MapPost("/remates/{id:long}/cancelar", async (HttpContext contexto, long id, MotivoEntrante entrante) =>
{
    // Confirmación extra para evitar anulaciones por error: si hay
    // vendedores dados de alta, hace falta un código de vendedor válido
    // (el mismo que se usa para loguear) — pensado como el legajo de quien
    // toma las apuestas. Sin ningún vendedor configurado (instalación de
    // un solo puesto) no se exige nada, como hasta ahora.
    var codigos = await accesos.LeerAsync();
    var usuario = entrante.Usuario;
    if (codigos.Vendedores.Count > 0)
    {
        var acceso = Permisos.Resolver(codigos, entrante.CodigoVendedor);
        ErrorDeNegocio.SiNo(acceso is { Rol: Rol.Vendedor or Rol.Administrador },
            "Para anular un pozo hace falta un código de vendedor válido.");
        if (string.IsNullOrWhiteSpace(usuario) && !string.IsNullOrWhiteSpace(acceso!.Casilla)) usuario = acceso.Casilla;
    }

    return Results.Json(await almacen.EscribirAsync("CANCELA_REMATE", estado =>
    {
        VerificarCasillaDeSesion(contexto, estado.BuscarRemate(id)?.Vendedor);
        var resultado = ServicioCorrecciones.CancelarRemate(estado, id, entrante.Motivo ?? "", usuario ?? estado.Configuracion.NombreVendedor, DateTimeOffset.Now);
        var aviso = resultado.NoSePudieron.Count == 0
            ? ""
            : $" No se pudieron anular: {string.Join("; ", resultado.NoSePudieron)}.";
        return new
        {
            mensaje = $"Remate {resultado.Remate.Numero} cancelado: {resultado.Cancelados.Count} boleto(s) anulados.{aviso}",
            remate = Vistas.Remate(estado, resultado.Remate)
        };
    }));
});

api.MapPut("/remates/{id:long}/retencion", async (long id, RetencionEntrante entrante) =>
    Results.Json(await almacen.EscribirAsync("MODIFICA_RETENCION", estado =>
    {
        var remate = ServicioCorrecciones.ModificarRetencion(estado, id, entrante.Retencion);
        return new
        {
            mensaje = $"Retención del remate {remate.Numero} corregida a {Plata.Porcentaje(remate.Retencion)}.",
            remate = Vistas.Remate(estado, remate)
        };
    })));

// --------------------------------------------------------------- boletos
api.MapGet("/boletos", async (HttpContext contexto, long? carreraId, long? remateId, string? texto, int? limite) =>
{
    var casillaDeSesion = contexto.Items["casilla"] as string;
    return await almacen.LeerAsync(e => Vistas.Boletos(e, carreraId, remateId, texto, limite ?? 200, casillaDeSesion));
});

api.MapGet("/boletos/{numero}", async (HttpContext contexto, string numero) =>
    await almacen.LeerAsync(e =>
    {
        var consulta = ServicioPagos.Consultar(e, numero);
        VerificarCasillaDeSesion(contexto, consulta.Boleto.Vendedor);
        return Vistas.BoletoConPago(e, consulta);
    }));

api.MapPost("/boletos/{numero}/cancelar", async (HttpContext contexto, string numero, MotivoEntrante entrante) =>
    Results.Json(await almacen.EscribirAsync("CANCELA_BOLETO", estado =>
    {
        VerificarCasillaDeSesion(contexto, estado.BuscarBoleto(numero)?.Vendedor);
        var boleto = ServicioCorrecciones.CancelarBoleto(estado, numero, entrante.Motivo ?? "", entrante.Usuario ?? estado.Configuracion.NombreVendedor, DateTimeOffset.Now);
        return new { mensaje = $"Boleto {boleto.Numero} CANCELADO.", boleto = Vistas.Boleto(boleto) };
    })));

api.MapPost("/boletos/{numero}/pagar", async (HttpContext contexto, string numero, PagoEntrante entrante) =>
    Results.Json(await almacen.EscribirAsync("PAGA_BOLETO", estado =>
    {
        VerificarCasillaDeSesion(contexto, estado.BuscarBoleto(numero)?.Vendedor);
        var boleto = ServicioPagos.Pagar(estado, numero, entrante.PagadoPor ?? "Pagadora", DateTimeOffset.Now);
        return new
        {
            mensaje = $"PAGADO boleto {boleto.Numero}: {Plata.Pesos(boleto.ImporteACobrar ?? 0m)}.",
            boleto = Vistas.Boleto(boleto)
        };
    })));

// Cobro conjunto: varios boletos de una misma persona, pagados juntos.
api.MapPost("/pagos/lote", async (HttpContext contexto, PagoVariosEntrante entrante) =>
    Results.Json(await almacen.EscribirAsync("PAGA_LOTE", estado =>
    {
        foreach (var numero in entrante.Numeros ?? new List<string>())
            VerificarCasillaDeSesion(contexto, estado.BuscarBoleto(numero)?.Vendedor);
        var boletos = ServicioPagos.PagarVarios(estado, entrante.Numeros ?? new List<string>(), entrante.PagadoPor ?? "Pagadora", DateTimeOffset.Now);
        var total = boletos.Sum(b => b.ImporteACobrar ?? 0m);
        return new
        {
            mensaje = $"PAGADOS {boletos.Count} boletos: {Plata.Pesos(total)}.",
            cantidad = boletos.Count,
            total,
            numeros = boletos.Select(b => b.Numero).ToList()
        };
    })));

// -------------------------------------------------------------- impresión
api.MapGet("/pagos/lote/comprobante", async (string numeros) =>
    Results.Content(await almacen.LeerAsync(e => Tickets.ComprobanteDePagos(e, numeros.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))), "text/html; charset=utf-8"));

api.MapPost("/pagos/lote/comprobante-termico", async (ImpresionTermicaVariosEntrante entrante) =>
{
    var datos = await almacen.LeerAsync(e => TicketsTermicos.ComprobanteDePagos(e, entrante.Numeros ?? new List<string>(), entrante.Columnas ?? 32));
    ImpresoraTermica.Imprimir(entrante.Impresora ?? "", datos);
    return Results.Json(new { mensaje = "Comprobante enviado a la impresora térmica." });
});

api.MapGet("/remates/{id:long}/tickets", async (long id) =>
    Results.Content(await almacen.LeerAsync(e => Tickets.DelRemate(e, id)), "text/html; charset=utf-8"));

api.MapGet("/boletos/{numero}/ticket", async (string numero) =>
    Results.Content(await almacen.LeerAsync(e => Tickets.DeUnBoleto(e, numero)), "text/html; charset=utf-8"));

api.MapGet("/boletos/{numero}/comprobante-pago", async (string numero) =>
    Results.Content(await almacen.LeerAsync(e => Tickets.ComprobantePago(e, numero)), "text/html; charset=utf-8"));

// --------------------------------------------- impresión térmica (RAW/ESC-POS)
// Alternativa a lo de arriba para el que tiene una impresora térmica: en
// vez de una página HTML que se imprime por el navegador, esto arma los
// comandos ESC/POS y se los manda directo a la impresora por Windows,
// sin pasar por ningún diálogo. El nombre de la impresora (y si se usa
// este modo o el del navegador) lo elige cada terminal por su cuenta,
// en Configuración — se manda en el cuerpo de cada pedido.
api.MapPost("/remates/{id:long}/ticket-termico", async (long id, ImpresionTermicaEntrante entrante) =>
{
    var datos = await almacen.LeerAsync(e => TicketsTermicos.DelRemate(e, id, entrante.Columnas ?? 32));
    ImpresoraTermica.Imprimir(entrante.Impresora ?? "", datos);
    return Results.Json(new { mensaje = "Ticket enviado a la impresora térmica." });
});

api.MapPost("/boletos/{numero}/ticket-termico", async (string numero, ImpresionTermicaEntrante entrante) =>
{
    var datos = await almacen.LeerAsync(e => TicketsTermicos.DeUnBoleto(e, numero, entrante.Columnas ?? 32));
    ImpresoraTermica.Imprimir(entrante.Impresora ?? "", datos);
    return Results.Json(new { mensaje = "Ticket enviado a la impresora térmica." });
});

api.MapPost("/boletos/{numero}/comprobante-pago-termico", async (string numero, ImpresionTermicaEntrante entrante) =>
{
    var datos = await almacen.LeerAsync(e => TicketsTermicos.ComprobantePago(e, numero, entrante.Columnas ?? 32));
    ImpresoraTermica.Imprimir(entrante.Impresora ?? "", datos);
    return Results.Json(new { mensaje = "Comprobante enviado a la impresora térmica." });
});

// Impresión agrupada por caja/vendedor: cada boleto sale por la
// impresora de SU caja según el caballo (ver ImpresionPorCaja.cs). Si
// una caja no tiene impresora configurada, o falla al imprimir, no
// frena a las otras — se informa boleto por boleto/caja por caja.
api.MapPost("/remates/{id:long}/ticket-termico-por-caja", async (long id, ImpresionTermicaEntrante entrante) =>
{
    var columnas = entrante.Columnas ?? 32;
    var grupos = await almacen.LeerAsync(estado =>
    {
        var boletos = estado.BoletosDelRemate(id).Where(b => b.Estado != EstadoBoleto.Cancelado).ToList();
        ErrorDeNegocio.SiNo(boletos.Count > 0, "Ese remate no tiene boletos.");
        var casilla = estado.BuscarRemate(id)?.Vendedor;

        return ImpresionPorCaja.AgruparPorCaja(boletos).Select(g => new GrupoDeImpresionPorCaja(
            g.Key,
            ImpresionPorCaja.ImpresoraDeLaCaja(estado.Configuracion, casilla, g.Key),
            TicketsTermicos.DeBoletos(estado, id, g.ToList(), columnas),
            g.Select(b => b.Numero).ToList())).ToList();
    });

    var resultados = new List<ResultadoImpresionPorCaja>();
    foreach (var grupo in grupos)
    {
        if (string.IsNullOrWhiteSpace(grupo.Impresora))
        {
            resultados.Add(new ResultadoImpresionPorCaja(grupo.Caja, false, null, $"No hay impresora configurada para la caja {grupo.Caja}.", grupo.Boletos));
            continue;
        }
        try
        {
            ImpresoraTermica.Imprimir(grupo.Impresora, grupo.Bytes);
            resultados.Add(new ResultadoImpresionPorCaja(grupo.Caja, true, grupo.Impresora, null, grupo.Boletos));
        }
        catch (Exception ex)
        {
            resultados.Add(new ResultadoImpresionPorCaja(grupo.Caja, false, grupo.Impresora, ex.Message, grupo.Boletos));
        }
    }

    var mensaje = resultados.Any(r => !r.Ok)
        ? "Se imprimió por caja, pero alguna caja tuvo un problema — revisá el detalle."
        : "Tickets enviados, cada uno a la impresora de su caja.";
    return Results.Json(new { mensaje, resultados });
});

api.MapPost("/boletos/{numero}/ticket-termico-por-caja", async (string numero, ImpresionTermicaEntrante entrante) =>
{
    var columnas = entrante.Columnas ?? 32;
    var preparado = await almacen.LeerAsync(estado =>
    {
        var boleto = estado.BuscarBoleto(numero) ?? throw new ErrorDeNegocio($"No existe el boleto {numero}.");
        var caja = ImpresionPorCaja.CajaDelCaballo(boleto.NumeroCaballo);
        var casilla = estado.BuscarRemate(boleto.RemateId)?.Vendedor;
        var impresora = ImpresionPorCaja.ImpresoraDeLaCaja(estado.Configuracion, casilla, caja);
        ErrorDeNegocio.SiNo(!string.IsNullOrWhiteSpace(impresora), $"No hay impresora configurada para la caja {caja} (caballo {boleto.NumeroCaballo}).");
        return (caja, impresora: impresora!, bytes: TicketsTermicos.DeUnBoleto(estado, numero, columnas));
    });

    ImpresoraTermica.Imprimir(preparado.impresora, preparado.bytes);
    return Results.Json(new { mensaje = $"Ticket enviado a la impresora de la caja {preparado.caja}.", caja = preparado.caja, impresora = preparado.impresora });
});

api.MapGet("/admin/impresoras", () =>
{
    var nombres = ImpresoraTermica.Listar();
    return Results.Json(new
    {
        impresoras = nombres,
        mensaje = OperatingSystem.IsWindows()
            ? (nombres.Count == 0 ? "No se encontró ninguna impresora instalada en esta PC." : null)
            : "El listado de impresoras sólo funciona corriendo en Windows. Se puede escribir el nombre a mano igual."
    });
});

// --------------------------------------------------------------- reportes
// De la jornada actual (en vivo) o de cualquiera archivada — cada reunión
// tiene su carpeta en "datos/reuniones" (ver AlmacenDeDatos), así que las
// viejas se listan desde el índice y se abren sólo cuando se pide un
// reporte. Al cerrar una reunión sus reportes quedan guardados con ella.
api.MapGet("/reportes/actual/imprimir", async () =>
    Results.Content(await almacen.LeerAsync(Reportes.DeReunion), "text/html; charset=utf-8"));

api.MapPost("/reportes/actual/imprimir-termico", async (ImpresionTermicaEntrante entrante) =>
{
    var datos = await almacen.LeerAsync(e => ReportesTermicos.DeReunion(e, entrante.Columnas ?? 32));
    ImpresoraTermica.Imprimir(entrante.Impresora ?? "", datos);
    return Results.Json(new { mensaje = "Reporte enviado a la impresora térmica." });
});

// Rendición por CAJA (registradora/impresora: caballos 1,4,7 -> caja 1, etc.).
// ?caja=N limita a una caja; ?carreraId=N limita a una carrera.
api.MapGet("/reportes/actual/por-caja/imprimir-ticket", async (int? caja, long? carreraId) =>
    Results.Content(await almacen.LeerAsync(e => ReportesDeCaja.RendicionPorCajaTicket(e, caja, carreraId)), "text/html; charset=utf-8"));

api.MapPost("/reportes/actual/por-caja/imprimir-termico", async (ImpresionTermicaEntrante entrante) =>
{
    var datos = await almacen.LeerAsync(e => ReportesDeCaja.RendicionPorCajaTermico(e, entrante.Columnas ?? 32, entrante.Caja, entrante.CarreraId));
    ImpresoraTermica.Imprimir(entrante.Impresora ?? "", datos);
    return Results.Json(new { mensaje = "Rendición por caja enviada a la impresora térmica." });
});

// Boletos "a pagar" (ganadores y reintegros sin cobrar): de una carrera o de toda la jornada.
api.MapGet("/reportes/actual/a-pagar/imprimir-ticket", async (long? carreraId) =>
    Results.Content(await almacen.LeerAsync(e => ReportesDeCaja.BoletosAPagarTicket(e, carreraId)), "text/html; charset=utf-8"));

api.MapPost("/reportes/actual/a-pagar/imprimir-termico", async (ImpresionTermicaEntrante entrante) =>
{
    var datos = await almacen.LeerAsync(e => ReportesDeCaja.BoletosAPagarTermico(e, entrante.Columnas ?? 32, entrante.CarreraId));
    ImpresoraTermica.Imprimir(entrante.Impresora ?? "", datos);
    return Results.Json(new { mensaje = "Boletos a pagar enviados a la impresora térmica." });
});

// Reporte por pozo: cada competidor con importe, descuento y neto a pagar.
// Un remate puntual, o todos los pozos de una carrera (un ticket por pozo).
api.MapGet("/reportes/actual/remates/{remateId:long}/imprimir-ticket", async (long remateId) =>
    Results.Content(await almacen.LeerAsync(e => Reportes.DePozoTicket(e, remateId)), "text/html; charset=utf-8"));

api.MapGet("/reportes/actual/carreras/{carreraId:long}/pozos/imprimir-ticket", async (long carreraId) =>
    Results.Content(await almacen.LeerAsync(e => Reportes.DePozosDeCarreraTicket(e, carreraId)), "text/html; charset=utf-8"));

api.MapPost("/reportes/actual/remates/{remateId:long}/imprimir-termico", async (long remateId, ImpresionTermicaEntrante entrante) =>
{
    var datos = await almacen.LeerAsync(e => ReportesTermicos.DePozo(e, remateId, entrante.Columnas ?? 32));
    ImpresoraTermica.Imprimir(entrante.Impresora ?? "", datos);
    return Results.Json(new { mensaje = "Reporte del pozo enviado a la impresora térmica." });
});

api.MapPost("/reportes/actual/carreras/{carreraId:long}/pozos/imprimir-termico", async (long carreraId, ImpresionTermicaEntrante entrante) =>
{
    var datos = await almacen.LeerAsync(e => ReportesTermicos.DePozosDeCarrera(e, carreraId, entrante.Columnas ?? 32));
    ImpresoraTermica.Imprimir(entrante.Impresora ?? "", datos);
    return Results.Json(new { mensaje = "Reportes de los pozos enviados a la impresora térmica." });
});

api.MapGet("/reportes/reuniones/{archivo}/carreras/{carreraId:long}/remates", async (string archivo, long carreraId) =>
    Results.Json(Vistas.Remates(await almacen.LeerReunionAsync(archivo), carreraId)));

api.MapGet("/reportes/reuniones/{archivo}/remates/{remateId:long}/imprimir-ticket", async (string archivo, long remateId) =>
    Results.Content(Reportes.DePozoTicket(await almacen.LeerReunionAsync(archivo), remateId), "text/html; charset=utf-8"));

api.MapGet("/reportes/reuniones/{archivo}/carreras/{carreraId:long}/pozos/imprimir-ticket", async (string archivo, long carreraId) =>
    Results.Content(Reportes.DePozosDeCarreraTicket(await almacen.LeerReunionAsync(archivo), carreraId), "text/html; charset=utf-8"));

api.MapPost("/reportes/reuniones/{archivo}/remates/{remateId:long}/imprimir-termico", async (string archivo, long remateId, ImpresionTermicaEntrante entrante) =>
{
    var datos = ReportesTermicos.DePozo(await almacen.LeerReunionAsync(archivo), remateId, entrante.Columnas ?? 32);
    ImpresoraTermica.Imprimir(entrante.Impresora ?? "", datos);
    return Results.Json(new { mensaje = "Reporte del pozo enviado a la impresora térmica." });
});

api.MapPost("/reportes/reuniones/{archivo}/carreras/{carreraId:long}/pozos/imprimir-termico", async (string archivo, long carreraId, ImpresionTermicaEntrante entrante) =>
{
    var datos = ReportesTermicos.DePozosDeCarrera(await almacen.LeerReunionAsync(archivo), carreraId, entrante.Columnas ?? 32);
    ImpresoraTermica.Imprimir(entrante.Impresora ?? "", datos);
    return Results.Json(new { mensaje = "Reportes de los pozos enviados a la impresora térmica." });
});

api.MapGet("/reportes/actual/carreras/{carreraId:long}/imprimir", async (long carreraId) =>
    Results.Content(await almacen.LeerAsync(e => Reportes.DeCarrera(e, carreraId)), "text/html; charset=utf-8"));

// Lo mismo que el reporte de arriba, pero en formato ticket angosto
// (80mm) en vez de A4 — para imprimirlo por el navegador en una
// impresora de recibo. Sólo tiene sentido para una carrera puntual (el
// de toda la reunión no entraría cómodo en un ticket).
api.MapGet("/reportes/actual/carreras/{carreraId:long}/imprimir-ticket", async (long carreraId) =>
    Results.Content(await almacen.LeerAsync(e => Reportes.DeCarreraTicket(e, carreraId)), "text/html; charset=utf-8"));

api.MapPost("/reportes/actual/carreras/{carreraId:long}/imprimir-termico", async (long carreraId, ImpresionTermicaEntrante entrante) =>
{
    var datos = await almacen.LeerAsync(e => ReportesTermicos.DeCarrera(e, carreraId, entrante.Columnas ?? 32));
    ImpresoraTermica.Imprimir(entrante.Impresora ?? "", datos);
    return Results.Json(new { mensaje = "Reporte enviado a la impresora térmica." });
});

api.MapGet("/reportes/reuniones", async () =>
{
    // Directo del índice: no se abre el estado.json de cada reunión.
    var reuniones = await almacen.ListarReunionesAsync();
    return Results.Json(reuniones.Select(r => new
    {
        archivo = r.Id,
        archivadoEn = r.CerradaEn,
        hipodromo = r.Hipodromo,
        codigoJornada = r.CodigoJornada,
        casilla = r.Casilla,
        fecha = r.Fecha,
        carreras = r.Carreras,
        boletos = r.Boletos,
        vendido = r.Vendido
    }));
});

// Reportes guardados de una reunión ("actual" = la que está en curso): los de cierre y los que se
// guardaron a pedido. Quedan tal cual se generaron.
api.MapGet("/reportes/reuniones/{archivo}/guardados", async (string archivo) =>
    Results.Json(await almacen.ListarReportesGuardadosAsync(archivo)));

api.MapGet("/reportes/reuniones/{archivo}/guardados/{nombre}", async (string archivo, string nombre) =>
    Results.Content(await almacen.LeerReporteGuardadoAsync(archivo, nombre), "text/html; charset=utf-8"));

// Guardar los reportes dos veces sin que haya cambiado nada sólo llena la carpeta de copias idénticas:
// se recuerda cómo estaban los datos la última vez y se rechaza el repetido.
string? huellaDeReportesGuardados = null;
api.MapPost("/reportes/actual/guardar", async () =>
{
    var (reportes, huella) = await almacen.LeerAsync(e => (ReportesDeLaJornada(e, DateTime.Now).ToList(), HuellaDe(e)));
    ErrorDeNegocio.SiNo(huella != huellaDeReportesGuardados,
        "Los reportes de la jornada ya están guardados y no hubo cambios desde entonces.");
    foreach (var (nombre, contenido) in reportes)
        await almacen.GuardarReporteAsync("actual", nombre, contenido);
    huellaDeReportesGuardados = huella;
    return Results.Json(new
    {
        mensaje = $"Se guardaron {reportes.Count} reporte(s) de la jornada en curso.",
        cantidad = reportes.Count,
        reportes = reportes.Select(r => r.Nombre)
    });
});

api.MapGet("/reportes/reuniones/{archivo}/carreras", async (string archivo) =>
    Results.Json(Vistas.Carreras(await almacen.LeerReunionAsync(archivo))));

api.MapGet("/reportes/reuniones/{archivo}/imprimir", async (string archivo) =>
    Results.Content(Reportes.DeReunion(await almacen.LeerReunionAsync(archivo)), "text/html; charset=utf-8"));

api.MapPost("/reportes/reuniones/{archivo}/imprimir-termico", async (string archivo, ImpresionTermicaEntrante entrante) =>
{
    var datos = ReportesTermicos.DeReunion(await almacen.LeerReunionAsync(archivo), entrante.Columnas ?? 32);
    ImpresoraTermica.Imprimir(entrante.Impresora ?? "", datos);
    return Results.Json(new { mensaje = "Reporte enviado a la impresora térmica." });
});

api.MapGet("/reportes/reuniones/{archivo}/por-caja/imprimir-ticket", async (string archivo, int? caja, long? carreraId) =>
    Results.Content(ReportesDeCaja.RendicionPorCajaTicket(await almacen.LeerReunionAsync(archivo), caja, carreraId), "text/html; charset=utf-8"));

api.MapPost("/reportes/reuniones/{archivo}/por-caja/imprimir-termico", async (string archivo, ImpresionTermicaEntrante entrante) =>
{
    var datos = ReportesDeCaja.RendicionPorCajaTermico(await almacen.LeerReunionAsync(archivo), entrante.Columnas ?? 32, entrante.Caja, entrante.CarreraId);
    ImpresoraTermica.Imprimir(entrante.Impresora ?? "", datos);
    return Results.Json(new { mensaje = "Rendición por caja enviada a la impresora térmica." });
});

api.MapGet("/reportes/reuniones/{archivo}/carreras/{carreraId:long}/imprimir", async (string archivo, long carreraId) =>
    Results.Content(Reportes.DeCarrera(await almacen.LeerReunionAsync(archivo), carreraId), "text/html; charset=utf-8"));

api.MapGet("/reportes/reuniones/{archivo}/carreras/{carreraId:long}/imprimir-ticket", async (string archivo, long carreraId) =>
    Results.Content(Reportes.DeCarreraTicket(await almacen.LeerReunionAsync(archivo), carreraId), "text/html; charset=utf-8"));

api.MapPost("/reportes/reuniones/{archivo}/carreras/{carreraId:long}/imprimir-termico", async (string archivo, long carreraId, ImpresionTermicaEntrante entrante) =>
{
    var datos = ReportesTermicos.DeCarrera(await almacen.LeerReunionAsync(archivo), carreraId, entrante.Columnas ?? 32);
    ImpresoraTermica.Imprimir(entrante.Impresora ?? "", datos);
    return Results.Json(new { mensaje = "Reporte enviado a la impresora térmica." });
});

// ------------------------------------------------------- exportar CSV/Excel
api.MapGet("/reportes/actual/exportar.csv", async () =>
    Results.File(await almacen.LeerAsync(Exportacion.BoletosDeReunion), "text/csv; charset=utf-8", "boletos.csv"));

api.MapGet("/reportes/actual/carreras/{carreraId:long}/exportar.csv", async (long carreraId) =>
    Results.File(await almacen.LeerAsync(e => Exportacion.BoletosDeCarrera(e, carreraId)), "text/csv; charset=utf-8", $"boletos-carrera-{carreraId}.csv"));

api.MapGet("/reportes/reuniones/{archivo}/exportar.csv", async (string archivo) =>
    Results.File(Exportacion.BoletosDeReunion(await almacen.LeerReunionAsync(archivo)), "text/csv; charset=utf-8", "boletos.csv"));

api.MapGet("/reportes/reuniones/{archivo}/carreras/{carreraId:long}/exportar.csv", async (string archivo, long carreraId) =>
    Results.File(Exportacion.BoletosDeCarrera(await almacen.LeerReunionAsync(archivo), carreraId), "text/csv; charset=utf-8", $"boletos-carrera-{carreraId}.csv"));

// ----------------------------------------------------------------- caja
api.MapGet("/resumen", async () => await almacen.LeerAsync(Vistas.ResumenDeCaja));

// Pizarra en vivo (Administrador y Jerárquico): pozo, retención efectiva y
// utilidad por casilla, carrera por carrera, de la jornada en curso.
api.MapGet("/pizarra", async () => await almacen.LeerAsync(Vistas.Pizarra));

// ------------------------------------------------------------ mantenimiento
api.MapPost("/admin/reiniciar", async (ReinicioEntrante entrante) =>
{
    ErrorDeNegocio.SiNo(string.Equals(entrante.Confirmacion?.Trim(), "REINICIAR", StringComparison.OrdinalIgnoreCase),
        "Para reiniciar los datos hay que escribir REINICIAR en el campo de confirmación.");

    await almacen.ReiniciarAsync(entrante.ConservarConfiguracion);
    return Results.Json(new { mensaje = "Jornada cerrada y archivada con sus reportes (carpeta 'datos/reuniones'). Arrancó una reunión nueva." });
});

string? huellaDelUltimoRespaldo = null;
api.MapPost("/admin/respaldar", async () =>
{
    var huella = await almacen.LeerAsync(HuellaDe);
    ErrorDeNegocio.SiNo(huella != huellaDelUltimoRespaldo, "Ya hay un respaldo de estos mismos datos: no hubo cambios desde el último.");
    var ruta = await almacen.RespaldarAsync("manual");
    huellaDelUltimoRespaldo = huella;
    return Results.Json(new { mensaje = $"Respaldo guardado en {ruta}" });
});

api.MapGet("/admin/info", () => Results.Json(new
{
    carpetaDatos = Path.GetFullPath(carpetaDatos),
    version = "1.0",
    direcciones = DireccionesDeRed(puerto)
}));

// ---------------------------------------------------------------- arranque
var direcciones = DireccionesDeRed(puerto);
Console.WriteLine();
Console.WriteLine("  ══════════════════════════════════════════════════════════");
Console.WriteLine("   REMATES — sistema de apuestas por remate P.G.0.");
Console.WriteLine("  ══════════════════════════════════════════════════════════");
Console.WriteLine($"   Abrir en esta PC:     http://localhost:{puerto}");
foreach (var direccion in direcciones.Where(d => !d.Contains("localhost")))
    Console.WriteLine($"   Desde otra terminal:  {direccion}");
Console.WriteLine("   (Desde otras PCs solo se ve la Pagadora; códigos por rol en Configuración.)");
Console.WriteLine($"   Datos en:             {Path.GetFullPath(carpetaDatos)}  ({(almacen is AlmacenSql ? "base SQLite" : "archivos JSON")})");
Console.WriteLine();
Console.WriteLine("   Para cerrar el sistema: cerrá esta ventana negra.");
Console.WriteLine("  ══════════════════════════════════════════════════════════");
Console.WriteLine();

if (abrirNavegador)
{
    try
    {
        Process.Start(new ProcessStartInfo($"http://localhost:{puerto}") { UseShellExecute = true });
    }
    catch
    {
        // Sin navegador disponible (p.ej. corriendo como servicio): no es un error.
    }
}

app.Run();
return;

// Huella de los datos de la reunión en curso: cambia si y sólo si cambió algo.
static string HuellaDe(EstadoGeneral estado) =>
    Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
        System.Text.Encoding.UTF8.GetBytes(JsonSerializer.Serialize(estado, AlmacenDeDatos.OpcionesJson))));

// Los reportes que se guardan con una reunión: jornada completa, rendición por vendedor y, de
// cada carrera, el detalle A4 y el ticket. Nombres con sello de fecha y hora.
static IEnumerable<(string Nombre, string Contenido)> ReportesDeLaJornada(EstadoGeneral estado, DateTime ahora)
{
    var sello = ahora.ToString("yyyyMMdd-HHmmss");
    var lista = new List<(string, string)>
    {
        ($"jornada-{sello}.html", Reportes.DeReunion(estado)),
        ($"por-caja-{sello}.html", ReportesDeCaja.RendicionPorCajaTicket(estado)),
    };
    foreach (var carrera in estado.Carreras.OrderBy(c => c.Numero))
    {
        lista.Add(($"carrera-{carrera.Numero}-{sello}.html", Reportes.DeCarrera(estado, carrera.Id)));
        lista.Add(($"carrera-{carrera.Numero}-ticket-{sello}.html", Reportes.DeCarreraTicket(estado, carrera.Id)));
    }
    return lista;
}

/// <summary>
/// Si la sesión está atada a una casilla puntual (un Vendedor, o una
/// Pagadora con código propio), sólo puede tocar lo de SU casilla — sin
/// casilla asignada (Administrador, o Pagadora/Vendedor sin una propia)
/// no hay restricción, igual que siempre.
/// </summary>
void VerificarCasillaDeSesion(HttpContext contexto, string? vendedorDelBoleto)
{
    var casillaDeSesion = contexto.Items["casilla"] as string;
    if (string.IsNullOrWhiteSpace(casillaDeSesion)) return;
    ErrorDeNegocio.SiNo(string.Equals(vendedorDelBoleto, casillaDeSesion, StringComparison.Ordinal),
        "Eso es de otra casilla.");
}

bool EsLocal(HttpContext contexto)
{
    if (todosPorRed) return false;
    var remota = contexto.Connection.RemoteIpAddress;
    if (remota is null) return true;
    if (remota.IsIPv4MappedToIPv6) remota = remota.MapToIPv4();
    if (IPAddress.IsLoopback(remota)) return true;
    // Entrar a esta misma PC por su dirección de red (192.168.x.x) también es local.
    var propia = contexto.Connection.LocalIpAddress;
    if (propia is not null && propia.IsIPv4MappedToIPv6) propia = propia.MapToIPv4();
    return propia is not null && remota.Equals(propia);
}

async Task<AccesoResuelto> ResolverAccesoAsync(HttpContext contexto)
{
    if (EsLocal(contexto)) return new AccesoResuelto(Rol.Administrador, null);
    var deSesion = sesiones.Buscar(contexto.Request.Cookies[CookieDeAcceso]);
    if (deSesion is not null) return deSesion;
    return Permisos.AccesoPorDefectoEnRed(await accesos.LeerAsync());
}

/// <summary>Evalúa lo que haya guardado, sin importar de qué formato es — lo usan tanto el middleware como GET /api/licencia.</summary>
static EstadoDeLicencia EvaluarLicencia(string? guardado, string idDeEquipo)
{
    if (string.IsNullOrWhiteSpace(guardado))
        return new EstadoDeLicencia("ninguno", false, false, null, "Hace falta un código de uso o un archivo de licencia para empezar.", false);

    if (LicenciaDeEquipo.EsFormato(guardado))
    {
        var r = LicenciaDeEquipo.Validar(guardado, idDeEquipo);
        return new EstadoDeLicencia("equipo", r.Valido, r.Vigente, r.Expira, r.Mensaje, r.Habilita("multicasilla"));
    }

    // El código corto (formato anterior) nunca trae características extra: multicasilla siempre apagado.
    var c = CodigoDeUso.Validar(guardado);
    return new EstadoDeLicencia("codigo", c.Valido, c.Vigente, c.Expira, c.Mensaje, false);
}

static IAlmacen CrearAlmacen(string[] args, string carpetaDatos)
{
    var pedido = args.FirstOrDefault(a => a.StartsWith("--almacen=", StringComparison.OrdinalIgnoreCase))?[10..]
        ?? Environment.GetEnvironmentVariable("REMATES_ALMACEN");
    var hayBase = File.Exists(Path.Combine(carpetaDatos, "remates.db"));

    // Por defecto SQL (si la carpeta tiene datos de archivos y no hay base, se importan solos la primera vez).
    // Sólo se usa el almacén de archivos si se lo pide a propósito con --almacen=archivos.
    var tipo = string.IsNullOrWhiteSpace(pedido) ? "sql" : pedido;
    if (hayBase && tipo.Equals("archivos", StringComparison.OrdinalIgnoreCase))
        Console.WriteLine("  ATENCIÓN: esta carpeta tiene una base SQL (remates.db) pero se pidió el almacén de archivos: los datos de la base NO se van a ver.");

    return tipo.ToLowerInvariant() switch
    {
        "archivos" => new AlmacenDeDatos(carpetaDatos),
        "sql" or "sqlite" => new AlmacenSql(carpetaDatos),
        _ => throw new InvalidOperationException($"Almacén desconocido: '{tipo}'. Opciones: archivos, sql."),
    };
}

static int LeerPuerto(string[] args)
{
    var desdeArgumento = args.FirstOrDefault(a => a.StartsWith("--puerto=", StringComparison.OrdinalIgnoreCase));
    if (desdeArgumento is not null && int.TryParse(desdeArgumento[9..], out var puerto)) return puerto;
    if (int.TryParse(Environment.GetEnvironmentVariable("REMATES_PUERTO"), out var deEntorno)) return deEntorno;
    return 80;
}

static string LeerCarpetaDatos(string[] args)
{
    var desdeArgumento = args.FirstOrDefault(a => a.StartsWith("--datos=", StringComparison.OrdinalIgnoreCase));
    if (desdeArgumento is not null) return desdeArgumento[8..];
    return Environment.GetEnvironmentVariable("REMATES_DATOS") ?? "datos";
}

// Busca la carpeta que realmente tiene "wwwroot" adentro, para usarla como
// content root sin importar desde donde se haya invocado el programa.
//
// - Publicado (Remates.exe / dotnet Remates.dll desde "publicado"): wwwroot
//   se copia al lado del ejecutable, así que AppContext.BaseDirectory ya
//   sirve tal cual.
// - "dotnet run --project src\Remates.Servidor" (o "dotnet run" parado
//   adentro de esa carpeta): wwwroot NO se copia a bin\Release\net8.0 — se
//   sirve por el manifiesto de "static web assets", que sólo se activa en
//   el ambiente Development. Como el programa no fija ese ambiente, hay que
//   subir desde la carpeta de bin hasta encontrar la carpeta del proyecto,
//   que es donde vive wwwroot de verdad.
static string ResolverRaizDeContenido()
{
    var candidata = new DirectoryInfo(AppContext.BaseDirectory);
    for (var subidas = 0; candidata is not null && subidas < 6; subidas++, candidata = candidata.Parent)
    {
        if (Directory.Exists(Path.Combine(candidata.FullName, "wwwroot")))
            return candidata.FullName;
    }

    // No se encontró: se deja el comportamiento por defecto (la carpeta del
    // ejecutable) y quedará el warning de siempre si falta wwwroot de verdad.
    return AppContext.BaseDirectory;
}

static List<string> DireccionesDeRed(int puerto)
{
    var direcciones = new List<string> { $"http://localhost:{puerto}" };
    try
    {
        foreach (var ip in Dns.GetHostAddresses(Dns.GetHostName())
                     .Where(ip => ip.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(ip)))
            direcciones.Add($"http://{ip}:{puerto}");
    }
    catch
    {
        // Sin red: alcanza con localhost.
    }
    return direcciones;
}

// ------------------------------------------------------- cuerpos entrantes
public sealed record CaballoEntrante(int Numero, string? Nombre);

public sealed record CarreraEntrante(int Numero, string? Nombre, List<CaballoEntrante>? Caballos)
{
    public IEnumerable<Caballo> ACaballos() =>
        (Caballos ?? new List<CaballoEntrante>()).Select(c => new Caballo { Numero = c.Numero, Nombre = c.Nombre ?? "" });
}

public sealed record JugadaEntrante(int NumeroCaballo, decimal Importe, int? NumeroCaballo2 = null, List<int>? Otros = null);
public sealed record RemateEntrante(long CarreraId, decimal? Retencion, string? Vendedor, List<JugadaEntrante>? Jugadas);
public sealed record SportEntrante(List<int>? Puestos, int? EmpateEnPrimero = null);
public sealed record MotivoEntrante(string? Motivo, string? Usuario, string? CodigoVendedor = null);
public sealed record RetencionEntrante(decimal Retencion);
public sealed record RetencionDeCarreraEntrante(decimal? Retencion, bool AplicarATodos);
public sealed record PorcentajeRematadorEntrante(decimal? Porcentaje);
public sealed record PagoEntrante(string? PagadoPor);
public sealed record PagoVariosEntrante(List<string>? Numeros, string? PagadoPor);
public sealed record ImpresionTermicaVariosEntrante(List<string>? Numeros, string? Impresora, int? Columnas);
public sealed record ReinicioEntrante(string? Confirmacion, bool ConservarConfiguracion);
public sealed record ImpresorasPorCajaEntrante(string? ImpresoraCaja1, string? ImpresoraCaja2, string? ImpresoraCaja3, int? ImpresoraDeEmergencia);
public sealed record CasillaEntrante(string? Nombre, decimal? RetencionPorDefecto, string? ImpresoraCaja1, string? ImpresoraCaja2, string? ImpresoraCaja3, int? ImpresoraDeEmergencia);
public sealed record LicenciaEntrante(string? Codigo, string? Lic);

/// <summary>Estado unificado de la licencia, sea código corto (formato anterior) o archivo .lic (atado al equipo).</summary>
public sealed record EstadoDeLicencia(string Tipo, bool Valido, bool Vigente, DateOnly? Expira, string? Mensaje, bool Multicasilla);

public sealed record AccesoEntrante(string? Codigo);

public sealed record ImpresionTermicaEntrante(string? Impresora, int? Columnas, int? Caja = null, long? CarreraId = null);
internal sealed record GrupoDeImpresionPorCaja(int Caja, string? Impresora, byte[] Bytes, List<string> Boletos);
public sealed record ResultadoImpresionPorCaja(int Caja, bool Ok, string? Impresora, string? Mensaje, List<string> Boletos);
