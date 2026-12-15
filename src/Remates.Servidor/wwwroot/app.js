// =====================================================================
// Pantalla del sistema de remates.
//
// Regla que se respeta en todo el archivo: la plata se guarda y se opera
// SIEMPRE como número; el texto es sólo para mostrar o para leer lo que
// tipeó el operador (ver formato.js). Ninguna cuenta se hace sobre un
// string ya formateado.
// =====================================================================

const $ = (selector) => document.querySelector(selector);
const $$ = (selector) => Array.from(document.querySelectorAll(selector));

const Estado = {
  configuracion: null,
  carreras: [],
  caja: null,
  carreraVentaId: null,
  pozo: [],              // [{ numero, otros?, nombre, importe }] — otros = demás caballos de una yunta (hasta 3); importe SIEMPRE número
  filaPozoSeleccionada: null,
  ultimaVenta: null,
  lotePago: [],          // cobro conjunto: [{ numero, carrera, remate, caballo, importe }]
  ultimoRemate: null,    // { carreraId, retencion, jugadas: [{ numero, nombre, importe }] } — para "Repetir último remate"
  seccion: 'venta',
  rol: 'administrador',   // lo corrige /api/acceso al arrancar
  pestanas: null,
  casilla: null,          // sólo si entró con el código de un Vendedor: su casilla es fija
  boletos: [],
  remates: [],
  boletoSeleccionado: null,
  carreraEnEdicion: null,
  pagoConsultado: null,
  imprimirAlGrabar: localStorage.getItem('imprimirAlGrabar') !== 'no',
  reportesReuniones: [],
  reporteCarrerasJornada: [],
  // Preferencia de impresión de ESTA terminal (no del sistema entero):
  // por navegador (como toda la vida, sirve con cualquier impresora
  // instalada en Windows) o directo por RAW/ESC-POS a una térmica. Se
  // guarda en el navegador de cada PC, así que cada terminal puede tener
  // su propia impresora sin que dependa de una única configuración
  // global del servidor.
  modoImpresion: localStorage.getItem('modoImpresion') || 'navegador',
  impresoraTermica: localStorage.getItem('impresoraTermica') || '',
  columnasTermica: parseInt(localStorage.getItem('columnasTermica') || '32', 10),
  // Pizarra: qué tarjetas de carrera quedaron desplegadas (colapsadas de
  // entrada, para no abarrotar la pantalla) y el texto del buscador —
  // sólo en memoria, no hace falta que sobreviva a un refresco de página.
  pizarraDesplegadas: new Set(),
  pizarraFiltro: '',
};

// --------------------------------------------------------------- utilidades

async function api(ruta, opciones = {}) {
  const configuracion = { headers: { 'Content-Type': 'application/json' }, method: opciones.metodo || 'GET' };
  if (opciones.cuerpo !== undefined) configuracion.body = JSON.stringify(opciones.cuerpo);

  const respuesta = await fetch('/api' + ruta, configuracion);
  const texto = await respuesta.text();
  let datos = null;
  if (texto) { try { datos = JSON.parse(texto); } catch { datos = { error: texto }; } }

  if (!respuesta.ok) throw new Error((datos && datos.error) || ('Error ' + respuesta.status));
  return datos;
}

let temporizadorAviso = null;
function avisar(mensaje, tipo = 'ok') {
  const aviso = $('#aviso');
  aviso.textContent = mensaje;
  aviso.className = 'aviso ' + tipo;
  clearTimeout(temporizadorAviso);
  if (tipo !== 'error') temporizadorAviso = setTimeout(() => aviso.classList.add('oculto'), 9000);
}

function limpiarAviso() { $('#aviso').classList.add('oculto'); }

function escapar(texto) {
  return String(texto ?? '').replace(/[&<>"']/g, (c) =>
    ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
}

async function conErrores(accion) {
  try { await accion(); }
  catch (error) { avisar(error.message, 'error'); }
}

const plata = Formato.formatearPlata;

// ------------------------------------------------------------- navegación

// La pagadora (por red) no ve Configuración: su impresora se elige en su propia pestaña.
function dondeConfigurarImpresora() {
  return !Estado.pestanas || Estado.pestanas.includes('configuracion') ? 'Configuración' : '“Impresión de esta terminal” (abajo en Pagadora)';
}

// Preferencia de impresión desde la pestaña Pagadora (se guarda en este navegador, igual que en Configuración).
function dibujarImpresionDePagadora() {
  $('#pgModo').value = Estado.modoImpresion === 'navegador' ? 'navegador' : 'termica';
  $('#pgImpresora').value = Estado.impresoraTermica;
  $('#pgColumnas').value = String(Estado.columnasTermica);
  $('#pgTermicaCampos').classList.toggle('oculto', $('#pgModo').value !== 'termica');
  api('/admin/impresoras').then((r) => {
    $('#pgListaImpresoras').innerHTML = (r.impresoras || []).map((n) => `<option value="${escapar(n)}">`).join('');
    $('#pgAvisoImpresoras').textContent = r.mensaje || '';
  }).catch(() => {});
}

function guardarImpresionDePagadora() {
  const modo = $('#pgModo').value;
  // Si estaba en "por caja" y no se toca el modo, se respeta.
  Estado.modoImpresion = modo === 'termica' && Estado.modoImpresion === 'termica-por-caja' ? 'termica-por-caja' : modo;
  Estado.impresoraTermica = $('#pgImpresora').value.trim();
  Estado.columnasTermica = parseInt($('#pgColumnas').value, 10) || 32;
  localStorage.setItem('modoImpresion', Estado.modoImpresion);
  localStorage.setItem('impresoraTermica', Estado.impresoraTermica);
  localStorage.setItem('columnasTermica', String(Estado.columnasTermica));
  if (modo === 'termica' && !Estado.impresoraTermica) return avisar('Guardado. Ojo: no elegiste ninguna impresora todavía.', 'info');
  avisar('Impresión de esta terminal guardada.', 'ok');
}

let temporizadorPizarra = null;
function irA(seccion) {
  if (Estado.pestanas && !Estado.pestanas.includes(seccion)) return;
  if (seccion === 'pizarra' && document.body.classList.contains('oculto-multicasilla')) return;
  Estado.seccion = seccion;
  $$('#pestanas button').forEach((b) => b.classList.toggle('activa', b.dataset.seccion === seccion));
  $$('.seccion').forEach((s) => s.classList.toggle('activa', s.id === 'seccion-' + seccion));

  if (seccion !== 'pizarra' && temporizadorPizarra) { clearInterval(temporizadorPizarra); temporizadorPizarra = null; }

  if (seccion === 'venta') $('#entradaCaballo').focus();
  if (seccion === 'boletos') { cargarBoletos(); cargarRemates(); }
  if (seccion === 'carreras') dibujarCarreras();
  if (seccion === 'pagadora') { $('#buscarPago').focus(); $('#buscarPago').select(); dibujarImpresionDePagadora(); }
  if (seccion === 'reportes') cargarReportesReuniones();
  if (seccion === 'pizarra') {
    cargarPizarra();
    if (!temporizadorPizarra) temporizadorPizarra = setInterval(cargarPizarra, 4000);
  }
  if (seccion === 'configuracion') { dibujarConfiguracion(); dibujarResumen(); }
}

// ------------------------------------------------------------ acceso por rol
// La PC donde corre el sistema ve todo. Desde la red solo se ve la Pagadora,
// salvo que se entre con el código de otro rol. Esto solo ordena la pantalla:
// quien manda es el servidor, que rechaza lo que el rol no puede hacer.

function aplicarAcceso(acceso) {
  Estado.rol = acceso.rol;
  Estado.pestanas = acceso.pestanas;
  // Si entró con el código de un Vendedor, su casilla es fija (no se elige en pantalla).
  Estado.casilla = acceso.casilla || null;
  $$('#pestanas button').forEach((b) => b.classList.toggle('oculto', !acceso.pestanas.includes(b.dataset.seccion)));

  const nombres = { administrador: 'Administrador', vendedor: 'Vendedor', pagadora: 'Pagadora', jerarquico: 'Jerárquico' };
  const recuadro = $('#acceso');
  recuadro.classList.toggle('oculto', acceso.local);
  $('#accesoRol').textContent = 'Acceso: ' + (nombres[acceso.rol] || acceso.rol) + (acceso.casilla ? ' (' + acceso.casilla + ')' : '');
  $('#btnAccesoIngresar').classList.toggle('oculto', !acceso.puedeIngresarCodigo);
  $('#btnAccesoSalir').classList.remove('oculto');
  dibujarCasillaVenta();

  // La primera pestaña que le toca (el HTML arranca en "venta").
  if (acceso.pestanas.length && !acceso.pestanas.includes(Estado.seccion)) irA(acceso.pestanas[0]);
}

async function ingresarConCodigo(codigo, mensaje) {
  codigo = codigo.trim();
  if (!codigo) { mensaje.textContent = 'Escribí el código.'; return; }
  try {
    await api('/acceso', { metodo: 'POST', cuerpo: { codigo } });
    location.reload();
  } catch (error) {
    mensaje.textContent = error.message;
  }
}

function conectarEventosDeAcceso() {
  $('#gaAccesoBtn').addEventListener('click', () => ingresarConCodigo($('#gaAccesoCodigo').value, $('#gaAccesoMensaje')));
  $('#gaAccesoCodigo').addEventListener('keydown', (e) => { if (e.key === 'Enter') { e.preventDefault(); $('#gaAccesoBtn').click(); } });

  $('#btnAccesoIngresar').addEventListener('click', () => {
    const campo = $('#accesoCodigo');
    if (campo.classList.contains('oculto')) { campo.classList.remove('oculto'); campo.focus(); return; }
    ingresarConCodigo(campo.value, { set textContent(t) { avisar(t, 'error'); } });
  });
  $('#accesoCodigo').addEventListener('keydown', (e) => { if (e.key === 'Enter') { e.preventDefault(); $('#btnAccesoIngresar').click(); } });
  $('#btnAccesoSalir').addEventListener('click', async () => {
    await api('/acceso/salir', { metodo: 'POST' }).catch(() => {});
    location.reload();
  });

  $('#btnGuardarAccesos').addEventListener('click', () => conErrores(async () => {
    const vendedores = $$('#tablaAccesoVendedores tbody tr').map((tr) => ({
      casilla: tr.querySelector('.accVendCasilla').value.trim(),
      codigo: tr.querySelector('.accVendCodigo').value.trim(),
    })).filter((v) => v.casilla || v.codigo);
    const pagadoras = $$('#tablaAccesoPagadoras tbody tr').map((tr) => ({
      casilla: tr.querySelector('.accPagCasilla').value.trim(),
      codigo: tr.querySelector('.accPagCodigo').value.trim(),
    })).filter((p) => p.casilla || p.codigo);

    const r = await api('/acceso/codigos', { metodo: 'PUT', cuerpo: {
      administrador: $('#cfgAccesoAdmin').value.trim(),
      jerarquico: $('#cfgAccesoJerarquico').value.trim(),
      vendedores,
      pagadoras,
    } });
    avisar(r.mensaje, 'ok');
  }));

  $('#btnAgregarAccesoVendedor').addEventListener('click', () => {
    $('#tablaAccesoVendedores tbody').insertAdjacentHTML('beforeend', filaInputAccesoVendedor());
  });
  $('#btnAgregarAccesoPagadora').addEventListener('click', () => {
    $('#tablaAccesoPagadoras tbody').insertAdjacentHTML('beforeend', filaInputAccesoPagadora());
  });
  $('#btnAgregarCasilla').addEventListener('click', () => {
    $('#tablaCasillas tbody').insertAdjacentHTML('beforeend', filaInputCasilla());
  });
  $('#btnGuardarCasillas').addEventListener('click', guardarCasillas);
  $('#btnCambiarLicencia').addEventListener('click', mostrarCambiarLicencia);

  // Botón "Quitar" de cualquier fila de las tres tablas de arriba.
  document.addEventListener('click', (e) => {
    if (e.target.matches('.btnQuitarFila')) e.target.closest('tr').remove();
  });
}

// Vuelve a mostrar la pantalla de activación para cargar una licencia nueva
// (por ejemplo, una que sume multicasilla) sin tener que reiniciar nada —
// "Cargar licencia"/"Activar código" ya hacen el resto (ver conectarEventosDeGate).
async function mostrarCambiarLicencia() {
  $('#gaMensaje').textContent = '';
  try {
    const estado = await api('/licencia');
    $('#gaIdEquipo').value = estado.idDeEquipo || '';
  } catch (error) { /* si falla, igual se puede intentar cargar una licencia nueva */ }
  $('#gaArchivoLic').value = '';
  $('#gaCodigo').value = '';
  $('#gaCodigoDeUso').classList.remove('oculto');
}

function filaInputAccesoVendedor(casilla = '', codigo = '') {
  return `<tr>
    <td class="solo-multicasilla"><input class="accVendCasilla" value="${escapar(casilla)}" placeholder="Nombre de la casilla" list="cfgListaCasillas"></td>
    <td><input class="accVendCodigo" value="${escapar(codigo)}" autocomplete="off" placeholder="Código"></td>
    <td class="solo-multicasilla"><button class="secundario btnQuitarFila" type="button">Quitar</button></td>
  </tr>`;
}

function filaInputAccesoPagadora(casilla = '', codigo = '') {
  return `<tr>
    <td class="solo-multicasilla"><input class="accPagCasilla" value="${escapar(casilla)}" placeholder="(todas)" list="cfgListaCasillas"></td>
    <td><input class="accPagCodigo" value="${escapar(codigo)}" autocomplete="off" placeholder="Código"></td>
    <td class="solo-multicasilla"><button class="secundario btnQuitarFila" type="button">Quitar</button></td>
  </tr>`;
}

function dibujarAccesos(codigos) {
  $('#cfgAccesoAdmin').value = codigos.administrador || '';
  $('#cfgAccesoJerarquico').value = codigos.jerarquico || '';
  // Sin multicasilla no hay botón "+ Agregar": siempre hay que dejar al
  // menos una fila dibujada para poder cargar el único código.
  const vendedores = (codigos.vendedores || []).length ? codigos.vendedores : [{}];
  const pagadoras = (codigos.pagadoras || []).length ? codigos.pagadoras : [{}];
  $('#tablaAccesoVendedores tbody').innerHTML = vendedores.map((v) => filaInputAccesoVendedor(v.casilla, v.codigo)).join('');
  $('#tablaAccesoPagadoras tbody').innerHTML = pagadoras.map((p) => filaInputAccesoPagadora(p.casilla, p.codigo)).join('');
}

// ------------------------------------------------------- casillas (multicasilla)

function filaInputCasilla(c = {}) {
  const opcionesEmergencia = [1, 2, 3].map((n) =>
    `<option value="${n}"${Number(c.impresoraDeEmergencia) === n ? ' selected' : ''}>${n}</option>`).join('');
  return `<tr>
    <td><input class="casNombre" value="${escapar(c.nombre || '')}" placeholder="Nombre"></td>
    <td><input class="casRetencion chico" inputmode="decimal" value="${c.retencionPorDefecto != null ? Formato.formatearEditable(c.retencionPorDefecto * 100) : ''}" placeholder="(por defecto)"></td>
    <td><input class="casImp1" value="${escapar(c.impresoraCaja1 || '')}" list="cfgListaImpresoras"></td>
    <td><input class="casImp2" value="${escapar(c.impresoraCaja2 || '')}" list="cfgListaImpresoras"></td>
    <td><input class="casImp3" value="${escapar(c.impresoraCaja3 || '')}" list="cfgListaImpresoras"></td>
    <td><select class="casEmergencia"><option value="">-</option>${opcionesEmergencia}</select></td>
    <td><button class="secundario btnQuitarFila" type="button">Quitar</button></td>
  </tr>`;
}

function dibujarCasillas(casillas) {
  $('#tablaCasillas tbody').innerHTML = casillas.map((c) => filaInputCasilla(c)).join('');
  $('#cfgListaCasillas').innerHTML = casillas.map((c) => `<option value="${escapar(c.nombre)}">`).join('');
}

function guardarCasillas() {
  return conErrores(async () => {
    const nuevas = $$('#tablaCasillas tbody tr').map((tr) => {
      const retencionTexto = tr.querySelector('.casRetencion').value.trim();
      const retencion = retencionTexto === '' ? null : Formato.parsearNumero(retencionTexto) / 100;
      const emergencia = tr.querySelector('.casEmergencia').value;
      return {
        nombre: tr.querySelector('.casNombre').value.trim(),
        retencionPorDefecto: isNaN(retencion) ? null : retencion,
        impresoraCaja1: tr.querySelector('.casImp1').value.trim(),
        impresoraCaja2: tr.querySelector('.casImp2').value.trim(),
        impresoraCaja3: tr.querySelector('.casImp3').value.trim(),
        impresoraDeEmergencia: emergencia ? parseInt(emergencia, 10) : null,
      };
    }).filter((c) => c.nombre);

    const configuracion = await api('/configuracion/casillas', { metodo: 'PUT', cuerpo: nuevas });
    Estado.configuracion = configuracion;
    avisar('Casillas guardadas.', 'ok');
    dibujarCasillas(configuracion.casillas || []);
    dibujarCasillaVenta();
  });
}

// ------------------------------------------------------------ carga inicial

async function cargarTodo() {
  const panorama = await api('/estado');
  Estado.configuracion = panorama.configuracion;
  Estado.carreras = panorama.carreras;
  Estado.caja = panorama.caja;

  $('#nombreHipodromo').textContent = panorama.configuracion.hipodromo;
  $('#datosJornada').textContent =
    `Jornada ${panorama.configuracion.codigoJornada} · ${panorama.configuracion.fecha} · retención ${Formato.formatearPorcentaje(panorama.configuracion.retencionPorDefecto)}`;
  $('#pieTerminal').textContent = 'Terminal: ' + panorama.configuracion.nombreVendedor;

  if (Estado.carreraVentaId && !Estado.carreras.some((c) => c.id === Estado.carreraVentaId)) Estado.carreraVentaId = null;
  if (!Estado.carreraVentaId) {
    const disponible = Estado.carreras.find((c) => !c.tieneSport && !c.anulada) || Estado.carreras[0];
    Estado.carreraVentaId = disponible ? disponible.id : null;
  }

  dibujarSelectoresDeCarrera();
  dibujarFichas();
  dibujarVenta();
  dibujarCarreras();
  dibujarResumen();
  dibujarCasillaVenta();
}

// ---- yunta: de 2 a 4 caballos que compiten a medias, rematados juntos ("3+5", "1+2+3+4").
const MAXIMO_YUNTA = 4;
function caballosDeJugada(j) { return [j.numero, ...(j.otros || [])]; }
function etiquetaDeJugada(j) { return caballosDeJugada(j).join('+'); }
function jugadaConCaballo(numero) { return Estado.pozo.find((j) => caballosDeJugada(j).includes(numero)); }
// "3" -> [3]; "3+5" (también "3-5" o "3/5"), hasta 4 caballos -> [3, 5] ordenado; cualquier otra cosa -> null.
function leerCaballos(texto) {
  const t = String(texto).trim();
  if (!new RegExp(`^\\d+(?:\\s*[+\\-\\/]\\s*\\d+){0,${MAXIMO_YUNTA - 1}}$`).test(t)) return null;
  const numeros = t.split(/[+\-\/]/).map((x) => parseInt(x, 10));
  if (numeros.some((n) => !n)) return null;
  return numeros.sort((x, y) => x - y);
}
function retencionDeLaCarrera(carrera) {
  return carrera?.retencion ?? Estado.configuracion?.retencionPorDefecto ?? 0.3;
}

// ------------------------------------------------------ casilla (multicasilla)
// Si entró con el código de un Vendedor, la casilla es la de su código (fija,
// no se elige). Si no, y hay casillas configuradas, se elige en pantalla y
// se recuerda por terminal (localStorage) — así cada PC puede "vender como"
// una casilla distinta sin que dependa de una única configuración global.
function casillaVentaElegida() {
  if (Estado.casilla) return Estado.casilla;
  const casillas = Estado.configuracion?.casillas || [];
  if (casillas.length === 0) return Estado.configuracion?.nombreVendedor || '';
  const guardada = localStorage.getItem('casillaVenta');
  return casillas.some((c) => c.nombre === guardada) ? guardada : casillas[0].nombre;
}

function dibujarCasillaVenta() {
  const campo = $('#campoCasillaVenta');
  const fija = $('#casillaVentaFija');
  if (Estado.casilla) {
    campo.classList.add('oculto');
    fija.classList.remove('oculto');
    fija.textContent = 'Casilla: ' + Estado.casilla;
    return;
  }
  fija.classList.add('oculto');
  const casillas = Estado.configuracion?.casillas || [];
  if (casillas.length === 0) { campo.classList.add('oculto'); return; }
  campo.classList.remove('oculto');
  const elegida = casillaVentaElegida();
  $('#casillaVenta').innerHTML = casillas.map((c) =>
    `<option value="${escapar(c.nombre)}"${c.nombre === elegida ? ' selected' : ''}>${escapar(c.nombre)}</option>`).join('');
}

function carreraActual() {
  return Estado.carreras.find((c) => c.id === Estado.carreraVentaId) || null;
}

function dibujarSelectoresDeCarrera() {
  const opciones = Estado.carreras
    .map((c) => `<option value="${c.id}">Carrera ${c.numero}${c.nombre ? ' — ' + escapar(c.nombre) : ''}${c.tieneSport ? ' (con sport)' : ''}${c.anulada ? ' (ANULADA)' : ''}</option>`)
    .join('');

  const selectorVenta = $('#carreraVenta');
  selectorVenta.innerHTML = opciones || '<option value="">— sin carreras cargadas —</option>';
  if (Estado.carreraVentaId) selectorVenta.value = String(Estado.carreraVentaId);

  const selectorBoletos = $('#carreraBoletos');
  const elegida = selectorBoletos.value;
  selectorBoletos.innerHTML = '<option value="">Todas las carreras</option>' + opciones;
  selectorBoletos.value = elegida;
}

// =====================================================================
// VENTA
// =====================================================================

function dibujarFichas() {
  const fichas = (Estado.configuracion?.fichas) || [];
  $('#fichas').innerHTML =
    fichas.map((f, i) => `<button type="button" data-ficha="${f}">+ ${Formato.formatearNumero(f)}${i < 9 ? ` <kbd>Ctrl+${i + 1}</kbd>` : ''}</button>`).join('') +
    '<button type="button" class="limpiar" data-limpiar="1">Limpiar precio <kbd>Esc</kbd></button>';
}

function sumarFicha(valor) {
  const campo = $('#entradaImporte');
  const actual = Formato.parsearNumero(campo.value);
  const base = isNaN(actual) ? 0 : actual;
  // Nunca se escribe con separador de miles: eso es lo que rompía la suma.
  campo.value = Formato.formatearEditable(base + valor);
  campo.focus();
  campo.select();
}

function dibujarVenta() {
  const carrera = carreraActual();
  const cuerpoCaballos = $('#tablaCaballos tbody');
  const avisoCarrera = $('#avisoCarrera');

  $('#retencionVenta').value = $('#retencionVenta').value ||
    Formato.formatearEditable(retencionDeLaCarrera(carrera) * 100);

  if (!carrera) {
    cuerpoCaballos.innerHTML = '<tr><td colspan="4" class="vacio">No hay carreras cargadas. Andá a “Carreras y sport” para dar de alta la primera.</td></tr>';
    avisoCarrera.classList.add('oculto');
    dibujarPozo();
    return;
  }

  if (carrera.anulada) {
    avisoCarrera.textContent = `La carrera ${carrera.numero} está ANULADA: no se puede vender. Lo apostado se devuelve en la pagadora.`;
    avisoCarrera.classList.remove('oculto');
  } else if (carrera.tieneSport) {
    avisoCarrera.textContent = `La carrera ${carrera.numero} ya tiene el sport cargado: no se puede vender más.`;
    avisoCarrera.classList.remove('oculto');
  } else {
    avisoCarrera.classList.add('oculto');
  }

  cuerpoCaballos.innerHTML = carrera.caballos.map((c) => {
    const enPozo = jugadaConCaballo(c.numero);
    const clases = [c.enJuego ? '' : 'retirado', enPozo ? 'en-pozo' : ''].filter(Boolean).join(' ');
    return `<tr class="${clases}" data-caballo="${c.numero}">
      <td class="num">${c.numero}</td>
      <td>${escapar(c.nombre) || '<span class="apagado">sin nombre</span>'}${c.enJuego ? '' : ' <span class="estado estado-Cancelado">RETIRADO</span>'}</td>
      <td class="der plata">${enPozo ? ((enPozo.otros || []).length ? `<span class="apagado">${etiquetaDeJugada(enPozo)}</span> ` : '') + plata(enPozo.importe) : '<span class="apagado">—</span>'}</td>
      <td class="der plata apagado">${c.jugado > 0 ? plata(c.jugado) : '—'}</td>
    </tr>`;
  }).join('');

  dibujarPozo();
}

function dibujarPozo() {
  const cuerpo = $('#tablaPozo tbody');

  if (Estado.pozo.length === 0) {
    cuerpo.innerHTML = '<tr><td colspan="4" class="vacio">Todavía no cargaste ningún caballo en este pozo.</td></tr>';
  } else {
    cuerpo.innerHTML = Estado.pozo.map((j) => `
      <tr data-fila="${j.numero}" class="${Estado.filaPozoSeleccionada === j.numero ? 'seleccionada' : ''}">
        <td class="num">${etiquetaDeJugada(j)}</td>
        <td>${escapar(j.nombre)}</td>
        <td class="der plata">${plata(j.importe)}</td>
        <td class="der"><button type="button" class="chico-boton" data-quitar="${j.numero}">✕</button></td>
      </tr>`).join('');
  }

  const pozo = Formato.sumar(Estado.pozo.map((j) => j.importe));
  const retencion = retencionElegida();
  const comision = Formato.redondear(pozo * retencion);

  $('#totalPozo').textContent = plata(pozo);
  $('#totalComision').textContent = plata(comision);
  $('#totalGanador').textContent = plata(pozo - comision);

  const carrera = carreraActual();
  $('#btnGrabar').disabled = Estado.pozo.length === 0 || !carrera || carrera.tieneSport || carrera.anulada;
  $('#btnRepetirRemate').disabled = !Estado.ultimoRemate;

  const faltan = carrera ? carrera.caballos.filter((c) => c.enJuego && !jugadaConCaballo(c.numero)).length : 0;
  $('#ayudaPozo').textContent = carrera
    ? (faltan === 0
        ? 'Están todos los caballos en juego cargados en el pozo.'
        : `Faltan ${faltan} caballo(s) en juego por cargar. Si repetís un caballo, se reescribe su precio.`)
    : 'Cargá caballo y precio.';
}

function retencionElegida() {
  const porcentaje = Formato.parsearNumero($('#retencionVenta').value);
  if (isNaN(porcentaje) || porcentaje < 0 || porcentaje > 100) return Estado.configuracion?.retencionPorDefecto ?? 0.3;
  return porcentaje / 100;
}

function agregarAlPozo() {
  limpiarAviso();
  const carrera = carreraActual();
  if (!carrera) return avisar('Primero cargá una carrera con sus caballos.', 'error');
  if (carrera.anulada) return avisar(`La carrera ${carrera.numero} está anulada.`, 'error');
  if (carrera.tieneSport) return avisar(`La carrera ${carrera.numero} ya tiene sport cargado.`, 'error');

  // Un caballo ("3") o una yunta, de dos a cuatro caballos que compiten a medias ("3+5", "1+2+3+4").
  const numeros = leerCaballos($('#entradaCaballo').value);
  if (!numeros) { $('#entradaCaballo').focus(); $('#entradaCaballo').select(); return avisar('Escribí el número de caballo (o hasta 4 con "+" para una yunta, por ejemplo 3+5 o 1+2+3+4).', 'error'); }
  if (new Set(numeros).size !== numeros.length) { $('#entradaCaballo').select(); return avisar('Una yunta necesita caballos distintos.', 'error'); }

  const caballos = [];
  for (const numero of numeros) {
    const caballo = carrera.caballos.find((c) => c.numero === numero);
    if (!caballo) { $('#entradaCaballo').select(); return avisar(`El caballo ${numero} no existe en la carrera ${carrera.numero}.`, 'error'); }
    if (!caballo.enJuego) { $('#entradaCaballo').select(); return avisar(`El caballo ${numero} está retirado del juego.`, 'error'); }
    caballos.push(caballo);
  }

  const importe = Formato.parsearNumero($('#entradaImporte').value);

  const [a, ...otros] = numeros;
  const esYunta = otros.length > 0;
  const existente = Estado.pozo.find((j) => etiquetaDeJugada(j) === numeros.join('+'));

  if (importe === 0 && existente) {
    // Poner en 0 el precio de un caballo/yunta ya cargado equivale a quitarlo (✕).
    const etiqueta = etiquetaDeJugada(existente);
    quitarDelPozo(existente.numero);
    avisar(`${esYunta ? 'Yunta' : 'Caballo'} ${etiqueta}: quitado del pozo (precio en 0).`, 'info');
    $('#entradaCaballo').value = '';
    $('#entradaImporte').value = '';
    $('#entradaCaballo').focus();
    return;
  }

  if (isNaN(importe) || importe <= 0) { $('#entradaImporte').focus(); $('#entradaImporte').select(); return avisar('Escribí un precio válido, mayor a cero.', 'error'); }

  if (existente) {
    existente.importe = Formato.redondear(importe);   // reescribe: no hay que sacarlo primero
    avisar(`${esYunta ? 'Yunta' : 'Caballo'} ${etiquetaDeJugada(existente)}: precio actualizado a ${plata(existente.importe)}.`, 'info');
  } else {
    // Un caballo no puede estar dos veces en el pozo (ni suelto y dentro de una yunta).
    const choque = numeros.map((n) => jugadaConCaballo(n)).find(Boolean);
    if (choque) {
      $('#entradaCaballo').select();
      return avisar(`El caballo ya está en el pozo como ${etiquetaDeJugada(choque)}. Sacalo primero (✕) para cargarlo de otra forma.`, 'error');
    }
    Estado.pozo.push({
      numero: a,
      otros,
      nombre: caballos.map((c) => c.nombre).filter(Boolean).join(' / '),
      importe: Formato.redondear(importe),
    });
  }
  Estado.pozo.sort((x, y) => x.numero - y.numero);

  $('#entradaCaballo').value = '';
  $('#entradaImporte').value = '';
  $('#entradaCaballo').focus();
  dibujarVenta();
}

function quitarDelPozo(numero) {
  Estado.pozo = Estado.pozo.filter((j) => j.numero !== numero);
  if (Estado.filaPozoSeleccionada === numero) Estado.filaPozoSeleccionada = null;
  dibujarVenta();
}

async function grabarRemate() {
  const carrera = carreraActual();
  if (!carrera) return avisar('No hay carrera seleccionada.', 'error');
  if (Estado.pozo.length === 0) return avisar('Cargá al menos un caballo antes de grabar.', 'error');

  const cuerpo = {
    carreraId: carrera.id,
    retencion: retencionElegida(),
    vendedor: casillaVentaElegida(),
    jugadas: Estado.pozo.map((j) => ({ numeroCaballo: j.numero, otros: j.otros || [], importe: j.importe })),
  };

  $('#btnGrabar').disabled = true;
  try {
    const resultado = await api('/remates', { metodo: 'POST', cuerpo });

    Estado.ultimaVenta = resultado;
    Estado.ultimoRemate = {
      carreraId: carrera.id,
      retencion: cuerpo.retencion,
      jugadas: Estado.pozo.map((j) => ({ numero: j.numero, otros: j.otros || [], nombre: j.nombre, importe: j.importe })),
    };
    Estado.pozo = [];
    Estado.filaPozoSeleccionada = null;
    $('#entradaCaballo').value = '';
    $('#entradaImporte').value = '';
    $('#retencionVenta').value = Formato.formatearEditable(retencionDeLaCarrera(carrera) * 100);

    await cargarTodo();
    dibujarUltimaVenta();
    avisar(resultado.mensaje, 'ok');
    $('#entradaCaballo').focus();

    if (Estado.imprimirAlGrabar) imprimirRemate(resultado.remate.id);
  } catch (error) {
    avisar(error.message, 'error');
  } finally {
    dibujarPozo();
  }
}

// Vuelve a cargar en el pozo lo mismo que el último remate grabado (misma
// carrera, mismos caballos e importes, misma retención). No graba nada:
// queda en pantalla para revisarlo y grabarlo con F2 (o ajustarlo antes).
function repetirUltimoRemate() {
  limpiarAviso();
  const ultimo = Estado.ultimoRemate;
  if (!ultimo) return avisar('Todavía no grabaste ningún remate en esta pantalla.', 'error');

  const carrera = Estado.carreras.find((c) => c.id === ultimo.carreraId);
  if (!carrera) return avisar('La carrera del último remate ya no existe.', 'error');
  if (carrera.tieneSport || carrera.anulada) return avisar(`La carrera ${carrera.numero} ya no admite ventas (sport cargado o anulada): no se puede repetir el remate.`, 'error');

  const vigentes = ultimo.jugadas.filter((j) => caballosDeJugada(j).every((n) => carrera.caballos.some((c) => c.numero === n && c.enJuego)));
  const omitidos = ultimo.jugadas.length - vigentes.length;
  if (vigentes.length === 0) return avisar('Todos los caballos del último remate están retirados.', 'error');

  Estado.carreraVentaId = carrera.id;
  Estado.pozo = vigentes.map((j) => ({ numero: j.numero, otros: j.otros || [], nombre: j.nombre, importe: j.importe }));
  Estado.filaPozoSeleccionada = null;
  $('#retencionVenta').value = Formato.formatearEditable(ultimo.retencion * 100);
  dibujarSelectoresDeCarrera();
  dibujarVenta();

  avisar(omitidos > 0
    ? `Se cargó el último remate (${omitidos} caballo(s) retirado(s) quedaron afuera). Revisalo y grabalo con F2.`
    : `Se cargó el último remate en el pozo. Revisalo y grabalo con F2.`, 'info');
  $('#entradaCaballo').focus();
}

function dibujarUltimaVenta() {
  const panel = $('#ultimaVenta');
  const venta = Estado.ultimaVenta;
  if (!venta) { panel.classList.add('oculto'); return; }

  panel.classList.remove('oculto');
  panel.innerHTML = `
    <h2>✔ Remate ${venta.remate.numero} grabado — carrera ${venta.remate.numeroCarrera}</h2>
    <div class="totales">
      <div><span>Pozo</span><b>${plata(venta.pozo)}</b></div>
      <div><span>Comisión</span><b>${plata(venta.comision)}</b></div>
      <div class="destacado"><span>Cobra el ganador</span><b>${plata(venta.alGanador)}</b></div>
    </div>
    <h3>Boletos emitidos — anotá o imprimí estos números</h3>
    <div class="boletos-emitidos">
      ${venta.boletos.map((b) => `
        <div class="boleto-emitido">
          <div class="numero">${escapar(b.numero)}</div>
          <div class="detalle">${(b.otrosCaballos || []).length ? 'Yunta' : 'Caballo'} ${b.etiquetaCaballo || b.numeroCaballo} · ${plata(b.importe)}</div>
        </div>`).join('')}
    </div>
    <div class="acciones">
      <button type="button" class="principal" data-imprimir-remate="${venta.remate.id}">Imprimir los ${venta.boletos.length} boletos</button>
      <button type="button" class="secundario" data-ocultar-venta="1">Ocultar</button>
      <label class="checkbox"><input type="checkbox" id="chkImprimirAuto" ${Estado.imprimirAlGrabar ? 'checked' : ''}> Imprimir automáticamente al grabar</label>
    </div>`;
}

// Según la preferencia de impresión: por navegador (de siempre), directo
// a UNA térmica de esta terminal, o repartido por caja/vendedor (cada
// boleto sale por la impresora de su caja según el caballo — se
// configura una vez para todo el sistema, no por terminal).
async function imprimirRemate(remateId) {
  if (Estado.modoImpresion === 'termica-por-caja') return imprimirTermicoPorCaja('/remates/' + remateId + '/ticket-termico-por-caja');
  if (Estado.modoImpresion === 'termica') return imprimirTermico('/remates/' + remateId + '/ticket-termico');
  window.open('/api/remates/' + remateId + '/tickets', '_blank', 'width=420,height=640');
}

async function imprimirBoleto(numero) {
  if (Estado.modoImpresion === 'termica-por-caja') return imprimirTermicoPorCaja('/boletos/' + encodeURIComponent(numero) + '/ticket-termico-por-caja');
  if (Estado.modoImpresion === 'termica') return imprimirTermico('/boletos/' + encodeURIComponent(numero) + '/ticket-termico');
  window.open('/api/boletos/' + encodeURIComponent(numero) + '/ticket', '_blank', 'width=420,height=640');
}

// El comprobante de pago es de la pagadora, no de las cajas de venta: no
// participa del reparto por caja aunque esa sea la preferencia elegida.
async function imprimirComprobantePago(numero) {
  if (Estado.modoImpresion === 'termica' || Estado.modoImpresion === 'termica-por-caja') {
    return imprimirTermico('/boletos/' + encodeURIComponent(numero) + '/comprobante-pago-termico');
  }
  window.open('/api/boletos/' + encodeURIComponent(numero) + '/comprobante-pago', '_blank', 'width=420,height=640');
}

async function imprimirTermico(ruta) {
  await conErrores(async () => {
    if (!Estado.impresoraTermica) throw new Error(`Falta elegir la impresora térmica en ${dondeConfigurarImpresora()}.`);
    await api(ruta, { metodo: 'POST', cuerpo: { impresora: Estado.impresoraTermica, columnas: Estado.columnasTermica } });
  });
}

async function imprimirTermicoPorCaja(ruta) {
  await conErrores(async () => {
    const resultado = await api(ruta, { metodo: 'POST', cuerpo: { columnas: Estado.columnasTermica } });
    avisar(resultado.mensaje, resultado.resultados?.some((r) => !r.ok) ? 'error' : 'ok');
  });
}

// =====================================================================
// BOLETOS Y REMATES
// =====================================================================

async function cargarBoletos() {
  await conErrores(async () => {
    const carreraId = $('#carreraBoletos').value;
    const texto = $('#buscarBoleto').value.trim();
    const parametros = new URLSearchParams();
    if (carreraId) parametros.set('carreraId', carreraId);
    if (texto) parametros.set('texto', texto);
    Estado.boletos = await api('/boletos?' + parametros.toString());
    dibujarBoletos();
  });
}

function dibujarBoletos() {
  const cuerpo = $('#tablaBoletos tbody');
  if (Estado.boletos.length === 0) {
    cuerpo.innerHTML = '<tr><td colspan="5" class="vacio">No hay boletos para mostrar.</td></tr>';
    return;
  }
  cuerpo.innerHTML = Estado.boletos.map((b) => `
    <tr data-boleto="${escapar(b.numero)}" class="${Estado.boletoSeleccionado?.numero === b.numero ? 'seleccionada' : ''}">
      <td><b>${escapar(b.numero)}</b></td>
      <td class="num">${b.etiquetaCaballo || b.numeroCaballo}</td>
      <td class="der plata">${plata(b.importe)}</td>
      <td><span class="estado estado-${b.estado}">${b.estado.toUpperCase()}</span></td>
      <td class="der plata">${b.importeACobrar ? plata(b.importeACobrar) : '<span class="apagado">—</span>'}</td>
    </tr>`).join('');
}

async function cargarRemates() {
  await conErrores(async () => {
    const carreraId = $('#carreraBoletos').value;
    Estado.remates = await api('/remates' + (carreraId ? '?carreraId=' + carreraId : ''));
    dibujarRemates();
  });
}

function dibujarRemates() {
  const cuerpo = $('#tablaRemates tbody');
  if (Estado.remates.length === 0) {
    cuerpo.innerHTML = '<tr><td colspan="6" class="vacio">Todavía no se grabó ningún remate.</td></tr>';
    return;
  }
  cuerpo.innerHTML = Estado.remates.map((r) => `
    <tr>
      <td class="num">${r.numero}</td>
      <td class="num">${r.numeroCarrera}</td>
      <td class="der plata">${plata(r.pozo)}</td>
      <td class="der">
        ${r.estado === 'Vigente'
          ? `<span class="editar-retencion">
               <input id="retencionRemate${r.id}" class="chico" inputmode="decimal" value="${Formato.formatearEditable(r.retencion * 100)}">%
               <button type="button" class="chico-boton" data-guardar-retencion="${r.id}" data-input-retencion="retencionRemate${r.id}">Guardar</button>
             </span>`
          : Formato.formatearPorcentaje(r.retencion)}
      </td>
      <td><span class="estado estado-${r.estado}">${r.estado.toUpperCase()}</span></td>
      <td class="der">
        <button type="button" class="chico-boton" data-ver-boletos-remate="${r.id}">Boletos</button>
        <button type="button" class="chico-boton" data-imprimir-remate="${r.id}">Imprimir</button>
        ${r.estado === 'Cancelado' ? '' : `<button type="button" class="chico-boton peligro" data-cancelar-remate="${r.id}" data-numero-remate="${r.numero}">Anular pozo</button>`}
      </td>
    </tr>
    <tr class="fila-boletos-remate oculto" data-boletos-de-remate="${r.id}"><td colspan="6"></td></tr>`).join('');
}

// Boletos (uno por caballo) de un remate puntual — para poder corregir
// (anular) la jugada de un solo caballo sin anular todo el pozo.
async function alternarBoletosDeRemate(remateId) {
  const fila = document.querySelector(`tr[data-boletos-de-remate="${remateId}"]`);
  if (!fila) return;
  if (!fila.classList.contains('oculto')) { fila.classList.add('oculto'); return; }

  await conErrores(async () => {
    const boletos = await api('/boletos?remateId=' + remateId);
    fila.querySelector('td').innerHTML = boletos.length ? `
      <table class="tabla chica">
        <thead><tr><th>Boleto</th><th class="num">Caballo</th><th class="der">Importe</th><th>Estado</th><th></th></tr></thead>
        <tbody>${boletos.map((b) => `
          <tr>
            <td>${escapar(b.numero)}</td>
            <td class="num">${b.etiquetaCaballo || b.numeroCaballo}</td>
            <td class="der plata">${plata(b.importe)}</td>
            <td><span class="estado estado-${b.estado}">${b.estado.toUpperCase()}</span></td>
            <td class="der">${b.estado !== 'Cancelado' && b.estado !== 'Pagado'
              ? `<button type="button" class="chico-boton peligro" data-cancelar-boleto="${escapar(b.numero)}">Quitar esta línea</button>` : ''}</td>
          </tr>`).join('')}</tbody>
      </table>` : '<p class="ayuda">Sin boletos.</p>';
    fila.classList.remove('oculto');
  });
}

async function seleccionarBoleto(numero) {
  await conErrores(async () => {
    Estado.boletoSeleccionado = await api('/boletos/' + encodeURIComponent(numero));
    dibujarDetalleBoleto();
    dibujarBoletos();
  });
}

function dibujarDetalleBoleto() {
  const panel = $('#detalleBoleto');
  const detalle = Estado.boletoSeleccionado;
  if (!detalle) { panel.classList.add('oculto'); return; }

  const b = detalle.boleto;
  panel.classList.remove('oculto');
  panel.innerHTML = `
    <h2>Boleto ${escapar(b.numero)} <span class="estado estado-${b.estado}">${b.estado.toUpperCase()}</span></h2>
    <table class="tabla">
      <tbody>
        <tr><td>Carrera / Remate</td><td class="der">${detalle.numeroCarrera} / ${detalle.numeroRemate}</td></tr>
        <tr><td>Caballo</td><td class="der"><b>${b.etiquetaCaballo || b.numeroCaballo}</b> ${escapar(b.nombreCaballo)}</td></tr>
        <tr><td>Importe apostado</td><td class="der plata"><b>${plata(b.importe)}</b></td></tr>
        <tr><td>Retención</td><td class="der">
          ${b.estado === 'Vendido'
            ? `<span class="editar-retencion">
                 <input id="retencionBoletoEditar" class="chico" inputmode="decimal" value="${Formato.formatearEditable(b.retencion * 100)}">%
                 <button type="button" class="chico-boton" data-guardar-retencion="${b.remateId}" data-input-retencion="retencionBoletoEditar">Guardar</button>
               </span>`
            : Formato.formatearPorcentaje(b.retencion)}
        </td></tr>
        <tr><td>Vendido</td><td class="der">${new Date(b.creadoEn).toLocaleString('es-AR')} · ${escapar(b.vendedor)}</td></tr>
        ${b.importeACobrar != null ? `<tr><td>A cobrar</td><td class="der plata"><b>${plata(b.importeACobrar)}</b></td></tr>` : ''}
        ${b.motivoReintegro ? `<tr><td>Reintegro</td><td class="der">${escapar(b.motivoReintegro)}</td></tr>` : ''}
        ${b.pagadoEn ? `<tr><td>Pagado</td><td class="der">${new Date(b.pagadoEn).toLocaleString('es-AR')} · ${escapar(b.pagadoPor)}</td></tr>` : ''}
        ${b.canceladoMotivo ? `<tr><td>Anulado</td><td class="der">${escapar(b.canceladoMotivo)}</td></tr>` : ''}
      </tbody>
    </table>
    <p class="ayuda">${escapar(detalle.explicacion)}</p>
    <div class="acciones">
      <button type="button" class="secundario" data-imprimir-boleto="${escapar(b.numero)}">Reimprimir</button>
      ${b.estado !== 'Cancelado' && b.estado !== 'Pagado'
        ? `<button type="button" class="peligro" data-cancelar-boleto="${escapar(b.numero)}">Anular este boleto</button>` : ''}
      ${detalle.cobra ? `<button type="button" class="principal" data-pagar-boleto="${escapar(b.numero)}">Pagar ${plata(detalle.importe)}</button>` : ''}
      <button type="button" class="secundario" data-cerrar-detalle="1">Cerrar</button>
    </div>`;
}

async function cancelarBoleto(numero) {
  const motivo = prompt(`Motivo de la anulación del boleto ${numero}:`, 'Error de carga');
  if (motivo === null) return;
  await conErrores(async () => {
    const resultado = await api('/boletos/' + encodeURIComponent(numero) + '/cancelar', { metodo: 'POST', cuerpo: { motivo } });
    avisar(resultado.mensaje, 'ok');
    Estado.boletoSeleccionado = null;
    $('#detalleBoleto').classList.add('oculto');
    await cargarTodo();
    await cargarBoletos();
    await cargarRemates();
  });
}

async function cancelarRemate(remateId, numeroRemate) {
  const motivo = prompt(`Se van a ANULAR todos los boletos del remate ${numeroRemate}.\n\nMotivo:`, 'Pozo mal armado');
  if (motivo === null) return;
  // Confirmación extra: si hay vendedores configurados, el servidor exige
  // un código de vendedor válido (el mismo del login) para anular un pozo.
  // En una instalación de un solo puesto (sin vendedores dados de alta) se
  // puede dejar en blanco.
  const codigoVendedor = prompt('Código de vendedor (para confirmar la anulación):', '');
  if (codigoVendedor === null) return;
  await conErrores(async () => {
    const resultado = await api('/remates/' + remateId + '/cancelar', { metodo: 'POST', cuerpo: { motivo, codigoVendedor } });
    avisar(resultado.mensaje, 'ok');
    await cargarTodo();
    await cargarBoletos();
    await cargarRemates();
  });
}

async function guardarRetencion(remateId, inputId) {
  const campo = document.getElementById(inputId);
  if (!campo) return;
  const porcentaje = Formato.parsearNumero(campo.value);
  if (isNaN(porcentaje) || porcentaje < 0 || porcentaje > 100) return avisar('La retención tiene que estar entre 0 y 100.', 'error');

  await conErrores(async () => {
    const resultado = await api('/remates/' + remateId + '/retencion', { metodo: 'PUT', cuerpo: { retencion: porcentaje / 100 } });
    avisar(resultado.mensaje, 'ok');
    await cargarRemates();
    if (Estado.boletoSeleccionado?.boleto.remateId == remateId) await seleccionarBoleto(Estado.boletoSeleccionado.boleto.numero);
  });
}

// =====================================================================
// CARRERAS Y SPORT
// =====================================================================

function dibujarCarreras() {
  const cuerpo = $('#tablaCarreras tbody');
  if (Estado.carreras.length === 0) {
    cuerpo.innerHTML = '<tr><td colspan="5" class="vacio">Todavía no hay carreras. Cargá la primera con el formulario de al lado.</td></tr>';
  } else {
    cuerpo.innerHTML = Estado.carreras.map((c) => `
      <tr data-carrera="${c.id}" class="${Estado.carreraEnEdicion === c.id ? 'seleccionada' : ''}">
        <td class="num">${c.numero}</td>
        <td>${escapar(c.nombre) || '<span class="apagado">—</span>'}</td>
        <td class="num">${c.caballos.length}</td>
        <td class="der plata">${plata(c.pozoVendido)}</td>
        <td>${c.anulada ? '<span class="estado estado-Cancelado">ANULADA</span>' : c.tieneSport ? `<span class="estado estado-Liquidado">1° ${(c.empateEnPrimero >= 2 ? c.puestos.slice(0, c.empateEnPrimero) : [c.puestos[0]]).join('.')}${c.empateEnPrimero >= 2 ? ' (empate)' : ''}</span>` : '<span class="apagado">pendiente</span>'}</td>
      </tr>`).join('');
  }
  dibujarEdicionDeCarrera();
}

function carreraEnEdicion() {
  return Estado.carreras.find((c) => c.id === Estado.carreraEnEdicion) || null;
}

function dibujarEdicionDeCarrera() {
  const carrera = carreraEnEdicion();
  $('#tituloEdicionCarrera').textContent = carrera ? `Carrera ${carrera.numero}` : 'Nueva carrera';
  $('#accionesCarrera').classList.toggle('oculto', !carrera);
  if (!carrera) return;

  const bloqueada = !!carrera.bloqueada;

  $('#carreraNumero').value = carrera.numero;
  $('#carreraNombre').value = carrera.nombre;
  $('#carreraCaballos').value = carrera.caballos.map((c) => `${c.numero} ${c.nombre}`.trim()).join('\n');
  // Una vez cerrada (con sport) y con algún boleto ya pagado, la carrera
  // queda congelada: tocarla podría desalinear lo que el apostador ya
  // cobró. Se deshabilita toda la edición en vez de dejar que el error
  // aparezca recién al guardar.
  for (const id of ['carreraNumero', 'carreraNombre', 'carreraCaballos', 'generarHasta', 'btnGenerarCaballos', 'btnGuardarCarrera', 'btnBorrarCarrera']) {
    $('#' + id).disabled = bloqueada;
  }
  $('#avisoCarreraBloqueada').classList.toggle('oculto', !bloqueada);
  $('#avisoCarreraBloqueada').textContent = carrera.anulada
    ? (carrera.conPagos
        ? 'Carrera ANULADA y con reintegros ya pagados: la anulación es definitiva.'
        : 'Carrera ANULADA: todo lo apostado se devuelve en la pagadora. Para volver a usarla, deshacé la anulación.')
    : carrera.conPagos
      ? 'Sport cargado y con boletos pagados: la carrera quedó cerrada, no se puede modificar, retirar ni reingresar.'
      : 'Sport cargado: la carrera está bloqueada (no se puede modificar, retirar ni reingresar). Para cambiarla, primero borrá el sport y volvé a cargarlo.';

  // Anular la carrera completa (reintegro de todo lo apostado) y, mientras no se haya pagado nada, deshacerlo.
  $('#btnAnularCarrera').classList.toggle('oculto', carrera.anulada || carrera.conPagos);
  $('#btnDeshacerAnulacion').classList.toggle('oculto', !carrera.anulada || carrera.conPagos);

  $('#tablaCaballosCarrera tbody').innerHTML = carrera.caballos.map((c) => `
    <tr class="${c.enJuego ? '' : 'retirado'}">
      <td class="num">${c.numero}</td>
      <td>${escapar(c.nombre) || '<span class="apagado">sin nombre</span>'}</td>
      <td>${c.enJuego ? '<span class="estado estado-Vendido">EN JUEGO</span>' : '<span class="estado estado-Cancelado">RETIRADO</span>'}</td>
      <td class="der plata">${c.jugado > 0 ? plata(c.jugado) : '—'}</td>
      <td class="der">${c.enJuego
        ? `<button type="button" class="chico-boton peligro" data-retirar="${c.numero}" ${bloqueada ? 'disabled' : ''}>Retirar</button>`
        : `<button type="button" class="chico-boton" data-reingresar="${c.numero}" ${bloqueada ? 'disabled' : ''}>Reingresar</button>`}</td>
    </tr>`).join('');

  // Con empate en el 1° ("2.1") el primer campo lleva a todos los empatados y los demás siguen con los puestos que quedan.
  const empatados = carrera.empateEnPrimero >= 2 ? carrera.empateEnPrimero : 1;
  $('#sport1').value = carrera.puestos.slice(0, empatados).join('.');
  for (let i = 1; i < 6; i++) $(`#sport${i + 1}`).value = carrera.puestos[empatados + i - 1] || '';
  $('#btnBorrarSport').classList.toggle('oculto', !carrera.tieneSport || carrera.conPagos);
  $('#btnCargarSport').textContent = carrera.tieneSport ? 'Sport ya cargado' : 'Cargar sport y liquidar';
  $('#btnCargarSport').disabled = carrera.tieneSport || carrera.anulada;

  if (!carrera.tieneSport) $('#resultadoSport').classList.add('oculto');

  // Comisión del rematador: no afecta boletos, se puede tocar siempre.
  $('#porcentajeRematadorCarrera').value = carrera.porcentajeRematadorPropio != null
    ? Formato.formatearEditable(carrera.porcentajeRematadorPropio * 100) : '';
  const globalRematador = (Estado.configuracion?.porcentajeRematador ?? 0.04) * 100;
  $('#porcentajeRematadorCarrera').placeholder = `(global: ${Formato.formatearEditable(globalRematador)}%)`;
}

async function fijarPorcentajeRematadorDeLaCarrera() {
  const carrera = carreraEnEdicion();
  if (!carrera) return avisar('No hay carrera seleccionada.', 'error');
  const texto = $('#porcentajeRematadorCarrera').value.trim();
  let porcentaje = null;
  if (texto !== '') {
    porcentaje = Formato.parsearNumero(texto);
    if (isNaN(porcentaje) || porcentaje < 0 || porcentaje > 100) return avisar('El porcentaje del rematador tiene que estar entre 0 y 100.', 'error');
  }
  await conErrores(async () => {
    const resultado = await api(`/carreras/${carrera.id}/porcentaje-rematador`, { metodo: 'PUT', cuerpo: { porcentaje: porcentaje === null ? null : porcentaje / 100 } });
    avisar(resultado.mensaje, 'ok');
    await cargarTodo();
  });
}

function leerCaballosDelTexto() {
  return $('#carreraCaballos').value
    .split('\n')
    .map((linea) => linea.trim())
    .filter((linea) => linea.length > 0)
    .map((linea) => {
      const partes = linea.split(/\s+/);
      const numero = parseInt(partes[0], 10);
      return { numero, nombre: partes.slice(1).join(' ') };
    })
    .filter((c) => !isNaN(c.numero));
}

async function guardarCarrera() {
  const numero = parseInt($('#carreraNumero').value, 10);
  if (!numero) return avisar('Poné el número de carrera.', 'error');

  const caballos = leerCaballosDelTexto();
  if (caballos.length === 0) return avisar('Cargá al menos un caballo (una línea por caballo).', 'error');

  const cuerpo = { numero, nombre: $('#carreraNombre').value.trim(), caballos };
  const editando = Estado.carreraEnEdicion;

  await conErrores(async () => {
    const carrera = editando
      ? await api('/carreras/' + editando, { metodo: 'PUT', cuerpo })
      : await api('/carreras', { metodo: 'POST', cuerpo });

    Estado.carreraEnEdicion = carrera.id;
    avisar(`Carrera ${carrera.numero} guardada con ${carrera.caballos.length} caballos.`, 'ok');
    await cargarTodo();
    dibujarCarreras();
  });
}

async function retirarCaballo(numero) {
  const carrera = carreraEnEdicion();
  if (!carrera) return;
  if (!confirm(`¿Retirar del juego al caballo ${numero} de la carrera ${carrera.numero}?\n\nLos boletos ya vendidos sobre él pasan a reintegro del 100%, sin comisión.`)) return;

  await conErrores(async () => {
    const resultado = await api(`/carreras/${carrera.id}/caballos/${numero}/retirar`, { metodo: 'POST' });
    avisar(resultado.mensaje, 'ok');
    await cargarTodo();
    dibujarCarreras();
  });
}

async function reingresarCaballo(numero) {
  const carrera = carreraEnEdicion();
  if (!carrera) return;
  await conErrores(async () => {
    const resultado = await api(`/carreras/${carrera.id}/caballos/${numero}/reingresar`, { metodo: 'POST' });
    avisar(resultado.mensaje, 'ok');
    await cargarTodo();
    dibujarCarreras();
  });
}

async function cargarSport() {
  const carrera = carreraEnEdicion();
  if (!carrera) return;

  // El 1° admite empate: "2.1" = el 2 y el 1 empatados en el ganador.
  const textoPrimero = String($('#sport1').value).trim();
  const primeros = textoPrimero.split('.').map((v) => v.trim()).filter((v) => v !== '');
  if (primeros.some((v) => !/^\d+$/.test(v))) return avisar('El 1° tiene que ser un número de caballo, o varios empatados separados por punto (ej. 2.1).', 'error');
  const empateEnPrimero = primeros.length >= 2 ? primeros.length : 0;
  const puestos = primeros.map(Number).concat([2, 3, 4, 5, 6]
    .map((i) => $(`#sport${i}`).value)
    .map((v) => parseInt(String(v).trim(), 10))
    .filter((n) => !isNaN(n)));

  if (puestos.length === 0) return avisar('Poné por lo menos el caballo ganador.', 'error');
  const ganador = empateEnPrimero ? `empate entre ${puestos.slice(0, empateEnPrimero).join(' y ')} (el pozo se divide en partes iguales)` : `ganador ${puestos[0]}`;
  if (!confirm(`Cargar el sport de la carrera ${carrera.numero} con ${ganador}.\n\nSe van a liquidar todos los pozos de la carrera. ¿Confirmás?`)) return;

  await conErrores(async () => {
    const resultado = await api(`/carreras/${carrera.id}/sport`, { metodo: 'POST', cuerpo: { puestos, empateEnPrimero } });
    avisar(resultado.mensaje, 'ok');

    $('#resultadoSport').classList.remove('oculto');
    $('#resultadoSport').innerHTML = `
      <div class="totales">
        <div><span>Pozos</span><b>${plata(resultado.totalPozos)}</b></div>
        <div><span>Comisión</span><b>${plata(resultado.totalComision)}</b></div>
        <div><span>Reintegros</span><b>${plata(resultado.reintegrado)}</b></div>
        <div class="destacado"><span>Total a pagar</span><b>${plata(resultado.totalAPagar)}</b></div>
      </div>
      <table class="tabla">
        <thead><tr><th class="num">Pozo</th><th class="der">Monto</th><th class="der">Comisión</th><th class="der">Al ganador</th><th>Boleto ganador</th></tr></thead>
        <tbody>${resultado.remates.map((r) => `
          <tr>
            <td class="num">${r.numeroRemate}</td>
            <td class="der plata">${plata(r.pozo)}</td>
            <td class="der plata">${plata(r.comision)}</td>
            <td class="der plata"><b>${plata(r.alGanador)}</b></td>
            <td>${r.boletoGanador ? escapar(r.boletoGanador) : `<span class="apagado">${r.reintegros} reintegro(s)</span>`}</td>
          </tr>`).join('')}</tbody>
      </table>`;

    await cargarTodo();
    dibujarCarreras();
  });
}

async function borrarSport() {
  const carrera = carreraEnEdicion();
  if (!carrera) return;
  if (!confirm(`¿Borrar el sport de la carrera ${carrera.numero}?\n\nLos boletos vuelven a estado VENDIDO y se puede cargar el resultado de nuevo.`)) return;

  await conErrores(async () => {
    const resultado = await api(`/carreras/${carrera.id}/sport`, { metodo: 'DELETE' });
    avisar(resultado.mensaje, 'ok');
    $('#resultadoSport').classList.add('oculto');
    await cargarTodo();
    dibujarCarreras();
  });
}

// Fija la retención de TODA la carrera: remates nuevos y pozos ya vendidos (sin sport).
async function fijarRetencionDeLaCarrera() {
  const carrera = carreraActual();
  if (!carrera) return avisar('No hay carrera seleccionada.', 'error');
  const porcentaje = Formato.parsearNumero($('#retencionVenta').value);
  if (isNaN(porcentaje) || porcentaje < 0 || porcentaje > 100) return avisar('La retención tiene que estar entre 0 y 100.', 'error');
  if (!confirm(`¿Fijar la retención de la carrera ${carrera.numero} en ${Formato.formatearEditable(porcentaje)}%?\n\nSe aplica a los remates nuevos y a todos los pozos ya vendidos de la carrera (mientras no tenga el sport cargado).`)) return;

  await conErrores(async () => {
    const resultado = await api(`/carreras/${carrera.id}/retencion`, { metodo: 'PUT', cuerpo: { retencion: porcentaje / 100, aplicarATodos: true } });
    avisar(resultado.mensaje, 'ok');
    await cargarTodo();
  });
}

async function anularCarrera() {
  const carrera = carreraEnEdicion();
  if (!carrera) return;
  if (!confirm(`¿ANULAR la carrera ${carrera.numero} completa?\n\nSe anulan todos sus pozos y cada boleto pasa a REINTEGRO por lo apostado (sin comisión). Mientras no se pague ningún boleto, se puede deshacer.`)) return;

  await conErrores(async () => {
    const resultado = await api(`/carreras/${carrera.id}/anular`, { metodo: 'POST', cuerpo: {} });
    avisar(resultado.mensaje, 'ok');
    $('#resultadoSport').classList.add('oculto');
    if (Estado.carreraVentaId === carrera.id) Estado.pozo = [];
    await cargarTodo();
    dibujarCarreras();
  });
}

async function deshacerAnulacion() {
  const carrera = carreraEnEdicion();
  if (!carrera) return;
  if (!confirm(`¿Deshacer la anulación de la carrera ${carrera.numero}?\n\nLos boletos vuelven a estado VENDIDO y hay que cargar el sport de nuevo.`)) return;

  await conErrores(async () => {
    const resultado = await api(`/carreras/${carrera.id}/deshacer-anulacion`, { metodo: 'POST', cuerpo: {} });
    avisar(resultado.mensaje, 'ok');
    await cargarTodo();
    dibujarCarreras();
  });
}

async function borrarCarrera() {
  const carrera = carreraEnEdicion();
  if (!carrera) return;
  if (!confirm(`¿Borrar la carrera ${carrera.numero}? Sólo se puede si no tiene boletos vendidos.`)) return;

  await conErrores(async () => {
    await api('/carreras/' + carrera.id, { metodo: 'DELETE' });
    avisar(`Carrera ${carrera.numero} borrada.`, 'ok');
    Estado.carreraEnEdicion = null;
    limpiarFormularioDeCarrera();
    await cargarTodo();
    dibujarCarreras();
  });
}

function limpiarFormularioDeCarrera() {
  Estado.carreraEnEdicion = null;
  $('#carreraNumero').value = Estado.carreras.length > 0 ? Math.max(...Estado.carreras.map((c) => c.numero)) + 1 : 1;
  $('#carreraNombre').value = '';
  $('#carreraCaballos').value = '';
  $('#resultadoSport').classList.add('oculto');
  dibujarCarreras();
}

// =====================================================================
// PAGADORA
// =====================================================================

// Un número de boleto es "<jornada>-<6 dígitos>" (ej. 192-000001). Un lector
// de código de barras puede pegar dos lecturas seguidas en el campo: se
// queda siempre con la PRIMERA y descarta lo que venga después.
const PATRON_BOLETO = /[A-Za-z0-9]+?-\d{6}/g;
let lecturaDePagoEnCurso = false;

function primerNumeroDeBoleto(texto) {
  const hallados = texto.match(PATRON_BOLETO);
  return hallados ? hallados[0] : texto.trim();
}

async function consultarPago() {
  // Una lectura a la vez: mientras se consulta una, no se acepta otra.
  if (lecturaDePagoEnCurso) return;
  const campo = $('#buscarPago');
  const numero = primerNumeroDeBoleto(campo.value);
  if (!numero) return;
  campo.value = numero;

  lecturaDePagoEnCurso = true;
  campo.readOnly = true;

  const panel = $('#resultadoPago');
  try {
    const consulta = await api('/boletos/' + encodeURIComponent(numero));
    Estado.pagoConsultado = consulta;
    const b = consulta.boleto;

    panel.classList.remove('oculto');
    panel.className = 'resultado-pago ' + (consulta.cobra ? 'cobra' : 'no-cobra');
    panel.innerHTML = `
      <div class="titulo">${consulta.cobra ? 'COBRA' : 'NO COBRA'}</div>
      <div class="importe">${plata(consulta.importe)}</div>
      <div class="detalle">
        Boleto <b>${escapar(b.numero)}</b> · carrera ${consulta.numeroCarrera} · remate ${consulta.numeroRemate} ·
        caballo <b>${b.etiquetaCaballo || b.numeroCaballo}</b> ${escapar(b.nombreCaballo)} · apostó ${plata(b.importe)}
      </div>
      <div class="detalle"><b>${escapar(consulta.explicacion)}</b></div>
      <div class="acciones" style="justify-content:center">
        ${consulta.cobra ? `<button type="button" class="principal alto" data-pagar-boleto="${escapar(b.numero)}">PAGAR ${plata(consulta.importe)} <kbd>F2</kbd></button>
        <button type="button" class="secundario alto" data-agregar-lote="${escapar(b.numero)}">Agregar al cobro conjunto <kbd>F4</kbd></button>` : ''}
        <button type="button" class="secundario" data-imprimir-boleto="${escapar(b.numero)}">Ver / imprimir ticket</button>
      </div>`;
  } catch (error) {
    Estado.pagoConsultado = null;
    panel.classList.remove('oculto');
    panel.className = 'resultado-pago no-cobra';
    panel.innerHTML = `<div class="titulo">No se encontró</div><div class="detalle">${escapar(error.message)}</div>`;
  } finally {
    // Se libera apenas termina la consulta (más un instante, para absorber
    // lo que el lector todavía esté tecleando) y queda seleccionado: la
    // próxima lectura reemplaza al número anterior, no se le suma.
    setTimeout(() => {
      lecturaDePagoEnCurso = false;
      campo.readOnly = false;
      if (Estado.seccion === 'pagadora') { campo.focus(); campo.select(); }
    }, 300);
  }
}

// ---- cobro conjunto: varios boletos de una misma persona, pagados juntos
function agregarAlLote() {
  const consulta = Estado.pagoConsultado;
  if (!consulta?.cobra) return avisar('Primero consultá un boleto que cobre.', 'error');
  const b = consulta.boleto;
  if (Estado.lotePago.some((x) => x.numero === b.numero)) return avisar(`El boleto ${b.numero} ya está en el cobro conjunto.`, 'error');
  Estado.lotePago.push({ numero: b.numero, carrera: consulta.numeroCarrera, remate: consulta.numeroRemate, caballo: b.etiquetaCaballo || b.numeroCaballo, importe: consulta.importe });
  limpiarAviso();
  dibujarLote();
  $('#resultadoPago').classList.add('oculto');
  const campo = $('#buscarPago');
  campo.value = '';
  campo.focus();
}

function quitarDelLote(numero) {
  Estado.lotePago = Estado.lotePago.filter((x) => x.numero !== numero);
  dibujarLote();
}

function dibujarLote() {
  const panel = $('#loteDePago');
  if (Estado.lotePago.length === 0) { panel.classList.add('oculto'); panel.innerHTML = ''; return; }
  const total = Formato.sumar(Estado.lotePago.map((x) => x.importe));
  panel.classList.remove('oculto');
  panel.innerHTML = `
    <h3>Cobro conjunto — ${Estado.lotePago.length} boleto(s)</h3>
    <table class="tabla">
      <thead><tr><th>Boleto</th><th class="num">Carrera</th><th class="num">Remate</th><th class="num">Cab.</th><th class="der">A cobrar</th><th></th></tr></thead>
      <tbody>${Estado.lotePago.map((x) => `
        <tr><td><b>${escapar(x.numero)}</b></td><td class="num">${x.carrera}</td><td class="num">${x.remate}</td><td class="num">${x.caballo}</td>
        <td class="der plata">${plata(x.importe)}</td>
        <td class="der"><button type="button" class="chico-boton" data-quitar-lote="${escapar(x.numero)}">✕</button></td></tr>`).join('')}
      </tbody>
    </table>
    <div class="resultado-pago cobra" style="margin-top:10px">
      <div class="titulo">TOTAL A COBRAR</div>
      <div class="importe">${plata(total)}</div>
      <div class="acciones" style="justify-content:center">
        <button type="button" class="principal alto" data-pagar-lote="1">PAGAR TODO (${Estado.lotePago.length}) ${plata(total)}</button>
        <button type="button" class="secundario" data-vaciar-lote="1">Vaciar</button>
      </div>
    </div>`;
}

async function pagarLote() {
  const numeros = Estado.lotePago.map((x) => x.numero);
  if (numeros.length === 0) return;
  const total = Formato.sumar(Estado.lotePago.map((x) => x.importe));
  if (!confirm(`¿Confirmás el PAGO de ${numeros.length} boleto(s) por ${plata(total)}?`)) return;
  await conErrores(async () => {
    const resultado = await api('/pagos/lote', {
      metodo: 'POST',
      cuerpo: { numeros, pagadoPor: Estado.configuracion.nombreVendedor },
    });
    Estado.lotePago = [];
    dibujarLote();
    avisar(resultado.mensaje, 'ok');
    imprimirComprobanteDeLote(numeros);
    $('#buscarPago').value = '';
    $('#resultadoPago').classList.add('oculto');
    $('#buscarPago').focus();
    await cargarTodo();
  });
}

function imprimirComprobanteDeLote(numeros) {
  if (Estado.modoImpresion === 'termica' || Estado.modoImpresion === 'termica-por-caja') {
    return conErrores(async () => {
      if (!Estado.impresoraTermica) throw new Error(`Falta elegir la impresora térmica en ${dondeConfigurarImpresora()}.`);
      await api('/pagos/lote/comprobante-termico', { metodo: 'POST', cuerpo: { numeros, impresora: Estado.impresoraTermica, columnas: Estado.columnasTermica } });
    });
  }
  window.open('/api/pagos/lote/comprobante?numeros=' + encodeURIComponent(numeros.join(',')), '_blank', 'width=420,height=640');
}

async function pagarBoleto(numero) {
  if (!confirm(`¿Confirmás el PAGO del boleto ${numero}?`)) return;
  await conErrores(async () => {
    const resultado = await api('/boletos/' + encodeURIComponent(numero) + '/pagar', {
      metodo: 'POST',
      cuerpo: { pagadoPor: Estado.configuracion.nombreVendedor },
    });
    avisar(resultado.mensaje, 'ok');
    imprimirComprobantePago(numero);
    if (Estado.lotePago.some((x) => x.numero === numero)) quitarDelLote(numero);

    if (Estado.seccion === 'pagadora') {
      $('#buscarPago').value = '';
      $('#resultadoPago').classList.add('oculto');
      $('#buscarPago').focus();
    }
    if (Estado.boletoSeleccionado) await seleccionarBoleto(numero);
    await cargarTodo();
    if (Estado.seccion === 'boletos') await cargarBoletos();
  });
}

// =====================================================================
// REPORTES
// =====================================================================

async function cargarReportesReuniones() {
  await conErrores(async () => {
    Estado.reportesReuniones = await api('/reportes/reuniones');
    dibujarReportesReuniones();
    await cargarCarrerasDelReporte();
  });
}

function dibujarReportesReuniones() {
  const selector = $('#reporteJornada');
  const elegida = selector.value || 'actual';
  selector.innerHTML = '<option value="actual">Jornada actual (en curso)</option>' +
    Estado.reportesReuniones.map((r) =>
      `<option value="${escapar(r.archivo)}">Jornada ${escapar(r.codigoJornada)} — ${escapar(r.fecha)} (${escapar(r.hipodromo)})</option>`).join('');
  selector.value = elegida;

  const cuerpo = $('#tablaReportesReuniones tbody');
  if (Estado.reportesReuniones.length === 0) {
    cuerpo.innerHTML = '<tr><td colspan="5" class="vacio">Todavía no se archivó ninguna jornada — se archiva sola al reiniciar datos.</td></tr>';
    return;
  }
  cuerpo.innerHTML = Estado.reportesReuniones.map((r) => `
    <tr data-jornada="${escapar(r.archivo)}">
      <td>${escapar(r.codigoJornada)}</td>
      <td>${escapar(r.fecha)}</td>
      <td class="der">${r.carreras}</td>
      <td class="der">${r.boletos}</td>
      <td>${new Date(r.archivadoEn).toLocaleString('es-AR')}</td>
    </tr>`).join('');
}

async function cargarCarrerasDelReporte() {
  const jornada = $('#reporteJornada').value || 'actual';
  const selector = $('#reporteCarrera');
  const elegida = selector.value;

  await conErrores(async () => {
    Estado.reporteCarrerasJornada = jornada === 'actual'
      ? Estado.carreras
      : await api('/reportes/reuniones/' + encodeURIComponent(jornada) + '/carreras');

    selector.innerHTML = '<option value="">Toda la reunión</option>' +
      Estado.reporteCarrerasJornada.map((c) =>
        `<option value="${c.id}">Carrera ${c.numero}${c.nombre ? ' — ' + escapar(c.nombre) : ''}</option>`).join('');
    selector.value = elegida;
  });

  actualizarVisibilidadBotonesDeTicket();
  await cargarPozosDelReporte();
  await cargarReportesGuardados();
}

// Reportes guardados de la jornada elegida (los de cierre y los que se guardaron a pedido).
function etiquetaDeReporteGuardado(nombre) {
  const m = nombre.match(/^(jornada|por-vendedor|por-caja|carrera-(\d+)-ticket|carrera-(\d+))-(\d{8})-(\d{6})\.html$/);
  if (!m) return nombre;
  if (m[1] === 'jornada') return 'Jornada completa';
  if (m[1] === 'por-vendedor') return 'Rendición por vendedor/caja';
  if (m[1] === 'por-caja') return 'Rendición por caja';
  return m[2] ? `Carrera ${m[2]} (ticket)` : `Carrera ${m[3]} (detalle A4)`;
}

async function cargarReportesGuardados() {
  const jornada = $('#reporteJornada').value || 'actual';
  $('#btnGuardarReportes').disabled = jornada !== 'actual';
  actualizarBotonesDeAPagar();
  const cuerpo = $('#tablaReportesGuardados tbody');
  await conErrores(async () => {
    const lista = await api('/reportes/reuniones/' + encodeURIComponent(jornada) + '/guardados');
    if (lista.length === 0) {
      cuerpo.innerHTML = '<tr><td colspan="2" class="vacio">Todavía no hay reportes guardados de esta jornada.</td></tr>';
      return;
    }
    cuerpo.innerHTML = lista.map((r) => `
      <tr>
        <td><a href="/api/reportes/reuniones/${encodeURIComponent(jornada)}/guardados/${encodeURIComponent(r.nombre)}" target="_blank" rel="noopener">${escapar(etiquetaDeReporteGuardado(r.nombre))}</a></td>
        <td>${new Date(r.creadoEn).toLocaleString('es-AR')}</td>
      </tr>`).join('');
  });
}

async function guardarReportesDeLaJornada() {
  await conErrores(async () => {
    const resultado = await api('/reportes/actual/guardar', { metodo: 'POST', cuerpo: {} });
    avisar(resultado.mensaje, 'ok');
    await cargarReportesGuardados();
  });
}

// Reporte por pozo: los remates de la carrera elegida en "Alcance".
async function cargarPozosDelReporte() {
  const jornada = $('#reporteJornada').value || 'actual';
  const carreraId = $('#reporteCarrera').value;
  const selector = $('#reportePozo');
  if (!carreraId) { selector.innerHTML = '<option value="">Elegí una carrera en “Alcance”</option>'; return; }

  const elegido = selector.value;
  await conErrores(async () => {
    const lista = jornada === 'actual'
      ? await api('/remates?carreraId=' + carreraId)
      : await api('/reportes/reuniones/' + encodeURIComponent(jornada) + '/carreras/' + carreraId + '/remates');
    const vivos = lista.filter((r) => r.estado !== 'Cancelado').sort((a, b) => a.numero - b.numero);
    selector.innerHTML = '<option value="">Todos los pozos de la carrera</option>' +
      vivos.map((r) => `<option value="${r.id}">Remate ${r.numero} — pozo ${plata(r.pozo)}</option>`).join('');
    selector.value = elegido;
  });
}

function rutaDeReportePorPozo(sufijo, prefijoApi) {
  const jornada = $('#reporteJornada').value || 'actual';
  const carreraId = $('#reporteCarrera').value;
  const remateId = $('#reportePozo').value;
  if (!carreraId) { avisar('Elegí una carrera en “Alcance” para el reporte por pozo.', 'error'); return null; }
  const base = (jornada === 'actual' ? '/reportes/actual' : '/reportes/reuniones/' + encodeURIComponent(jornada));
  const ruta = remateId ? `${base}/remates/${remateId}/${sufijo}` : `${base}/carreras/${carreraId}/pozos/${sufijo}`;
  return prefijoApi ? '/api' + ruta : ruta;
}

function verPorPozoTicket() {
  const url = rutaDeReportePorPozo('imprimir-ticket', true);
  if (url) window.open(url, '_blank', 'width=420,height=640');
}

async function imprimirPorPozoTermico() {
  const ruta = rutaDeReportePorPozo('imprimir-termico', false);
  if (!ruta) return;
  await conErrores(async () => {
    if (!Estado.impresoraTermica) throw new Error(`Falta elegir la impresora térmica en ${dondeConfigurarImpresora()}.`);
    const resultado = await api(ruta, { metodo: 'POST', cuerpo: { impresora: Estado.impresoraTermica, columnas: Estado.columnasTermica } });
    avisar(resultado.mensaje, 'ok');
  });
}

// El formato ticket (80mm, por el navegador) sólo tiene sentido para una
// carrera puntual, no para toda la reunión junta. La impresión térmica
// (RAW) sí sirve para las dos: de toda la reunión sale como totales por
// carrera (misma lógica que el reporte A4), y de una carrera puntual
// sale como los totales de esa carrera sola.
function actualizarVisibilidadBotonesDeTicket() {
  const hayCarreraElegida = !!$('#reporteCarrera').value;
  $('#btnImprimirReporteTicket').classList.toggle('oculto', !hayCarreraElegida);
}

function imprimirReporte() {
  const jornada = $('#reporteJornada').value || 'actual';
  const carreraId = $('#reporteCarrera').value;
  const base = jornada === 'actual' ? '/api/reportes/actual' : '/api/reportes/reuniones/' + encodeURIComponent(jornada);
  const url = carreraId ? `${base}/carreras/${carreraId}/imprimir` : `${base}/imprimir`;
  window.open(url, '_blank');
}

function imprimirReporteTicket() {
  const jornada = $('#reporteJornada').value || 'actual';
  const carreraId = $('#reporteCarrera').value;
  if (!carreraId) return;
  const base = jornada === 'actual' ? '/api/reportes/actual' : '/api/reportes/reuniones/' + encodeURIComponent(jornada);
  window.open(`${base}/carreras/${carreraId}/imprimir-ticket`, '_blank', 'width=420,height=640');
}

async function imprimirReporteTermico() {
  await conErrores(async () => {
    const jornada = $('#reporteJornada').value || 'actual';
    const carreraId = $('#reporteCarrera').value;
    if (!Estado.impresoraTermica) throw new Error(`Falta elegir la impresora térmica en ${dondeConfigurarImpresora()}.`);
    const base = jornada === 'actual' ? '/reportes/actual' : '/reportes/reuniones/' + encodeURIComponent(jornada);
    const ruta = carreraId ? `${base}/carreras/${carreraId}/imprimir-termico` : `${base}/imprimir-termico`;
    const resultado = await api(ruta, {
      metodo: 'POST',
      cuerpo: { impresora: Estado.impresoraTermica, columnas: Estado.columnasTermica },
    });
    avisar(resultado.mensaje, 'ok');
  });
}

function exportarReporteCsv() {
  const jornada = $('#reporteJornada').value || 'actual';
  const carreraId = $('#reporteCarrera').value;
  const base = jornada === 'actual' ? '/api/reportes/actual' : '/api/reportes/reuniones/' + encodeURIComponent(jornada);
  const url = carreraId ? `${base}/carreras/${carreraId}/exportar.csv` : `${base}/exportar.csv`;
  window.open(url, '_blank');
}

// Rendición por caja (registradora) y boletos a pagar: usan el alcance
// de carrera elegido arriba (vacío = toda la jornada).
function baseDeReportes() {
  const jornada = $('#reporteJornada').value || 'actual';
  return jornada === 'actual' ? '/reportes/actual' : '/reportes/reuniones/' + encodeURIComponent(jornada);
}

function consultaDeCaja() {
  const partes = [];
  const caja = $('#reporteCaja').value;
  const carreraId = $('#reporteCarrera').value;
  if (caja) partes.push('caja=' + caja);
  if (carreraId) partes.push('carreraId=' + carreraId);
  return partes.length ? '?' + partes.join('&') : '';
}

function verPorCajaTicket() {
  window.open(`/api${baseDeReportes()}/por-caja/imprimir-ticket${consultaDeCaja()}`, '_blank', 'width=420,height=640');
}

async function imprimirPorCajaTermico() {
  await conErrores(async () => {
    if (!Estado.impresoraTermica) throw new Error(`Falta elegir la impresora térmica en ${dondeConfigurarImpresora()}.`);
    const caja = $('#reporteCaja').value;
    const carreraId = $('#reporteCarrera').value;
    const resultado = await api(`${baseDeReportes()}/por-caja/imprimir-termico`, {
      metodo: 'POST',
      cuerpo: {
        impresora: Estado.impresoraTermica, columnas: Estado.columnasTermica,
        caja: caja ? Number(caja) : null, carreraId: carreraId ? Number(carreraId) : null,
      },
    });
    avisar(resultado.mensaje, 'ok');
  });
}

function verAPagarTicket() {
  const carreraId = $('#reporteCarrera').value;
  window.open(`/api/reportes/actual/a-pagar/imprimir-ticket${carreraId ? '?carreraId=' + carreraId : ''}`, '_blank', 'width=420,height=640');
}

async function imprimirAPagarTermico() {
  await conErrores(async () => {
    if (!Estado.impresoraTermica) throw new Error(`Falta elegir la impresora térmica en ${dondeConfigurarImpresora()}.`);
    const carreraId = $('#reporteCarrera').value;
    const resultado = await api('/reportes/actual/a-pagar/imprimir-termico', {
      metodo: 'POST',
      cuerpo: { impresora: Estado.impresoraTermica, columnas: Estado.columnasTermica, carreraId: carreraId ? Number(carreraId) : null },
    });
    avisar(resultado.mensaje, 'ok');
  });
}

function actualizarBotonesDeAPagar() {
  const esActual = ($('#reporteJornada').value || 'actual') === 'actual';
  $('#btnVerAPagarTicket').disabled = !esActual;
  $('#btnImprimirAPagarTermico').disabled = !esActual;
}

// =====================================================================
// CONFIGURACIÓN
// =====================================================================

function dibujarConfiguracion() {
  const c = Estado.configuracion;
  if (!c) return;
  $('#cfgHipodromo').value = c.hipodromo;
  $('#cfgCodigo').value = c.codigoJornada;
  $('#cfgFecha').value = c.fecha;
  $('#cfgRetencion').value = Formato.formatearEditable(c.retencionPorDefecto * 100);
  $('#cfgRematador').value = Formato.formatearEditable((c.porcentajeRematador ?? 0.04) * 100);
  $('#cfgVendedor').value = c.nombreVendedor;
  $('#cfgFichas').value = c.fichas.map((f) => Formato.formatearEditable(f)).join(', ');
  $('#cfgTextoLegal').value = c.textoLegal || '';

  if (Estado.rol === 'administrador') {
    api('/acceso/codigos').then(dibujarAccesos).catch(() => {});
  }

  api('/admin/info').then((info) => {
    $('#rutaDatos').innerHTML = `Los datos se guardan en <code>${escapar(info.carpetaDatos)}</code>.<br>` +
      `Otras terminales pueden entrar por: ${info.direcciones.map((d) => `<code>${escapar(d)}</code>`).join(' · ')}`;
  }).catch(() => {});

  api('/licencia').then((estado) => {
    $('#estadoCodigoDeUso').textContent = estado.mensaje || '';
  }).catch(() => {});

  dibujarPreferenciaDeImpresion();
  dibujarImpresorasPorCaja(c);
  dibujarCasillas(c.casillas || []);
}

function dibujarPreferenciaDeImpresion() {
  $('#cfgModoImpresion').value = Estado.modoImpresion;
  $('#cfgImpresoraTermica').value = Estado.impresoraTermica;
  $('#cfgColumnasTermica').value = String(Estado.columnasTermica);

  // El campo de impresora de ESTA terminal hace falta en los dos modos
  // térmicos: en "termica" es la única impresora; en "termica-por-caja"
  // se usa igual para el comprobante de pago de la pagadora, que no
  // participa del reparto por caja.
  const esTermica = Estado.modoImpresion === 'termica' || Estado.modoImpresion === 'termica-por-caja';
  $('#cfgTermicaCampos').classList.toggle('oculto', !esTermica);
  $('#cfgAvisoTerminalPorCaja').textContent = Estado.modoImpresion === 'termica-por-caja'
    ? 'En este modo, esta impresora se usa sólo para el comprobante de pago (si esta terminal es la pagadora). Los tickets de venta van por caja, más abajo.'
    : '';

  if (esTermica) {
    api('/admin/impresoras').then((r) => {
      $('#cfgListaImpresoras').innerHTML = (r.impresoras || []).map((n) => `<option value="${escapar(n)}">`).join('');
      $('#cfgAvisoImpresoras').textContent = r.mensaje || '';
    }).catch(() => {});
  }
}

function dibujarImpresorasPorCaja(config) {
  $('#cfgImpresoraCaja1').value = config.impresoraCaja1 || '';
  $('#cfgImpresoraCaja2').value = config.impresoraCaja2 || '';
  $('#cfgImpresoraCaja3').value = config.impresoraCaja3 || '';
  $('#cfgImpresoraDeEmergencia').value = config.impresoraDeEmergencia ? String(config.impresoraDeEmergencia) : '';
}

function guardarPreferenciaDeImpresion() {
  Estado.modoImpresion = $('#cfgModoImpresion').value;
  Estado.impresoraTermica = $('#cfgImpresoraTermica').value.trim();
  Estado.columnasTermica = parseInt($('#cfgColumnasTermica').value, 10) || 32;

  localStorage.setItem('modoImpresion', Estado.modoImpresion);
  localStorage.setItem('impresoraTermica', Estado.impresoraTermica);
  localStorage.setItem('columnasTermica', String(Estado.columnasTermica));

  if (Estado.modoImpresion === 'termica' && !Estado.impresoraTermica) {
    return avisar('Guardado. Ojo: no elegiste ninguna impresora térmica todavía.', 'info');
  }
  avisar('Preferencia de impresión de esta terminal guardada.', 'ok');
}

function guardarImpresorasPorCaja() {
  return conErrores(async () => {
    const cuerpo = {
      impresoraCaja1: $('#cfgImpresoraCaja1').value.trim(),
      impresoraCaja2: $('#cfgImpresoraCaja2').value.trim(),
      impresoraCaja3: $('#cfgImpresoraCaja3').value.trim(),
      impresoraDeEmergencia: $('#cfgImpresoraDeEmergencia').value ? parseInt($('#cfgImpresoraDeEmergencia').value, 10) : null,
    };
    const configuracion = await api('/configuracion/impresoras-por-caja', { metodo: 'PUT', cuerpo });
    Estado.configuracion = configuracion;
    avisar('Impresoras por caja guardadas.', 'ok');
  });
}

async function guardarConfiguracion() {
  const retencion = Formato.parsearNumero($('#cfgRetencion').value);
  if (isNaN(retencion) || retencion < 0 || retencion > 100) return avisar('La retención tiene que estar entre 0 y 100.', 'error');
  const rematador = Formato.parsearNumero($('#cfgRematador').value);
  if (isNaN(rematador) || rematador < 0 || rematador > 100) return avisar('El porcentaje del rematador tiene que estar entre 0 y 100.', 'error');

  const fichas = $('#cfgFichas').value.split(',')
    .map((f) => Formato.parsearNumero(f))
    .filter((f) => !isNaN(f) && f > 0);

  const cuerpo = {
    hipodromo: $('#cfgHipodromo').value.trim(),
    codigoJornada: $('#cfgCodigo').value.trim(),
    fecha: $('#cfgFecha').value,
    retencionPorDefecto: retencion / 100,
    porcentajeRematador: rematador / 100,
    nombreVendedor: $('#cfgVendedor').value.trim(),
    fichas,
    textoLegal: $('#cfgTextoLegal').value.trim(),
  };

  await conErrores(async () => {
    await api('/configuracion', { metodo: 'PUT', cuerpo });
    avisar('Configuración guardada.', 'ok');
    await cargarTodo();
    dibujarConfiguracion();
  });
}

// --------------------------------------------------------------- pizarra

async function cargarPizarra() {
  try {
    const pizarra = await api('/pizarra');
    dibujarPizarra(pizarra);
  } catch (error) {
    if (Estado.seccion === 'pizarra') avisar(error.message, 'error');
  }
}

// Tarjeta por casilla (no tabla): en un celular angosto entra una sola por
// fila, sin scroll horizontal; en una pantalla más ancha entran varias
// solas, por el auto-fill del grid (ver .pz-grid en estilos.css).
function tarjetaCasillaPizarra(c) {
  return `<div class="pz-tarjeta solo-multicasilla">
    <div class="pz-nombre">${escapar(c.casilla)}</div>
    <div class="pz-fila"><span>Pozo bruto</span><b class="plata">${plata(c.pozoBruto)}</b></div>
    <div class="pz-fila"><span>Retención</span><b>${Formato.formatearPorcentaje(c.retencionEfectiva)}</b></div>
    <div class="pz-fila destacado"><span>Utilidad</span><b class="plata">${plata(c.utilidad)}</b></div>
    <div class="pz-fila chico"><span>${c.utilidadReal ? 'Real' : 'Estimada'} · ${c.remates} remate(s) · ${c.boletos} boleto(s)</span></div>
  </div>`;
}

// Estado de la carrera en la pizarra: no hay (todavía) un campo propio
// para "abierta ahora mismo", así que se infiere de lo que ya se tiene —
// cerrada (con sport o anulada), abierta (ya se le vendió algo y sigue
// programada) o programada (todavía nadie le vendió nada).
function estadoPizarraCarrera(c) {
  if (c.estado === 'ConResultado' || c.estado === 'Anulada') return { texto: 'Cerrada', clase: 'cerrada' };
  if (c.pozoBruto > 0) return { texto: 'Abierta', clase: 'abierta' };
  return { texto: 'Programada', clase: 'programada' };
}

// % de comisión (retención efectiva) de la carrera entera, para el pie.
function comisionPizarraCarrera(c) {
  return c.pozoBruto > 0 ? c.utilidad / c.pozoBruto : 0;
}

function dibujarPizarra(pizarra) {
  Estado.pizarra = pizarra;   // para poder re-filtrar/replegar sin pedirla de nuevo
  const filtro = Estado.pizarraFiltro.trim().toLowerCase();
  const carreras = !filtro ? pizarra.carreras : pizarra.carreras.filter((c) =>
    String(c.numero).includes(filtro) || (c.nombre || '').toLowerCase().includes(filtro));

  const cont = $('#pizarraCarreras');
  cont.innerHTML = carreras.length ? carreras.map((c) => {
    const estado = estadoPizarraCarrera(c);
    const pct = Formato.formatearPorcentaje(comisionPizarraCarrera(c));
    const colapsada = !Estado.pizarraDesplegadas.has(c.carreraId);
    return `
    <div class="panel pz-carrera ${colapsada ? 'pz-colapsada' : ''}" data-carrera-pizarra="${c.carreraId}">
      <div class="pz-carrera-titulo" data-toggle-pizarra="${c.carreraId}">
        <h3>Carrera ${c.numero}${c.nombre ? ' — ' + escapar(c.nombre) : ''}</h3>
        <span class="etiqueta pz-estado-${estado.clase}">${estado.texto}</span>
        <span class="pz-carrera-pie-colapsado">
          <span>Total <b class="plata">${plata(c.pozoBruto)}</b></span>
          <span>Utilidad <b class="plata">${plata(c.utilidad)}</b></span>
          <span>Comisión <b>${pct}</b></span>
        </span>
        <button type="button" class="chico-boton pz-toggle">${colapsada ? 'Ver ▾' : 'Ocultar ▴'}</button>
      </div>
      ${c.casillas.length ? `
        <div class="pz-grid">${c.casillas.map(tarjetaCasillaPizarra).join('')}</div>
        <div class="pz-resumen">
          <span>Total carrera <b class="plata">${plata(c.pozoBruto)}</b></span>
          <span>Utilidad <b class="plata">${plata(c.utilidad)}</b></span>
          <span>Comisión <b>${pct}</b></span>
        </div>` : '<p class="ayuda">Sin remates vigentes.</p>'}
    </div>`;
  }).join('') : `<p class="ayuda">${filtro ? 'Ninguna carrera coincide con la búsqueda.' : 'Todavía no se corrió ninguna carrera.'}</p>`;

  const total = pizarra.totalJornada;
  $('#pizarraTotal').innerHTML = pizarra.totalPorCasilla.length
    ? pizarra.totalPorCasilla.map(tarjetaCasillaPizarra).join('') + `
      <div class="pz-tarjeta pz-total-jornada">
        <div class="pz-nombre">${escapar(total.casilla)}</div>
        <div class="pz-fila"><span>Pozo bruto</span><b class="plata">${plata(total.pozoBruto)}</b></div>
        <div class="pz-fila"><span>Retención</span><b>${Formato.formatearPorcentaje(total.retencionEfectiva)}</b></div>
        <div class="pz-fila destacado"><span>Utilidad</span><b class="plata">${plata(total.utilidad)}</b></div>
        <div class="pz-fila chico"><span>${total.utilidadReal ? 'Real' : 'Estimada'} · ${total.remates} remate(s) · ${total.boletos} boleto(s)</span></div>
      </div>`
    : '<p class="ayuda">Sin remates vigentes.</p>';
}

function alternarCarreraPizarra(carreraId) {
  carreraId = Number(carreraId);
  if (Estado.pizarraDesplegadas.has(carreraId)) Estado.pizarraDesplegadas.delete(carreraId);
  else Estado.pizarraDesplegadas.add(carreraId);
  if (Estado.pizarra) dibujarPizarra(Estado.pizarra);
}

function dibujarResumen() {
  const caja = Estado.caja;
  if (!caja) return;
  $('#tablaResumen tbody').innerHTML = `
    <tr><td>Vendido (pozos)</td><td class="der plata"><b>${plata(caja.vendido)}</b></td></tr>
    <tr><td>Comisión del hipódromo</td><td class="der plata">${plata(caja.comision)}</td></tr>
    <tr><td>A pagar a ganadores</td><td class="der plata">${plata(caja.aPagarGanadores)}</td></tr>
    <tr><td>A reintegrar</td><td class="der plata">${plata(caja.aReintegrar)}</td></tr>
    <tr><td>Ya pagado en ventanilla</td><td class="der plata">${plata(caja.pagado)}</td></tr>
    <tr><td><b>Pendiente de pago</b></td><td class="der plata"><b>${plata(caja.pendienteDePago)}</b></td></tr>
    <tr><td>Anulado</td><td class="der plata">${plata(caja.cancelado)}</td></tr>
    <tr><td>Boletos / remates / carreras</td><td class="der">${caja.boletos} / ${caja.remates} / ${caja.carreras}</td></tr>
    <tr><td>Carreras con sport cargado</td><td class="der">${caja.carrerasConSport} de ${caja.carreras}</td></tr>`;
}

async function reiniciarDatos() {
  const confirmacion = $('#confirmacionReinicio').value.trim();
  if (confirmacion.toUpperCase() !== 'REINICIAR') return avisar('Para reiniciar hay que escribir REINICIAR en el campo de confirmación.', 'error');
  if (!confirm('Se van a borrar TODAS las carreras, remates y boletos.\n\nAntes se guarda un respaldo automático. ¿Confirmás?')) return;

  await conErrores(async () => {
    const resultado = await api('/admin/reiniciar', {
      metodo: 'POST',
      cuerpo: { confirmacion, conservarConfiguracion: $('#conservarConfiguracion').checked },
    });
    $('#confirmacionReinicio').value = '';
    Estado.pozo = [];
    Estado.ultimaVenta = null;
    Estado.lotePago = [];
    Estado.ultimoRemate = null;
    Estado.carreraEnEdicion = null;
    Estado.carreraVentaId = null;
    Estado.boletoSeleccionado = null;
    $('#detalleBoleto').classList.add('oculto');
    $('#ultimaVenta').classList.add('oculto');
    await cargarTodo();
    dibujarResumen();
    avisar(resultado.mensaje, 'ok');
  });
}

// =====================================================================
// EVENTOS
// =====================================================================

function conectarEventos() {
  $('#pestanas').addEventListener('click', (e) => {
    const boton = e.target.closest('button[data-seccion]');
    if (boton) irA(boton.dataset.seccion);
  });

  // ---- venta
  $('#carreraVenta').addEventListener('change', (e) => {
    Estado.carreraVentaId = Number(e.target.value) || null;
    Estado.pozo = [];
    $('#retencionVenta').value = Formato.formatearEditable(retencionDeLaCarrera(carreraActual()) * 100);
    dibujarVenta();
  });
  $('#retencionVenta').addEventListener('input', dibujarPozo);
  $('#btnAgregar').addEventListener('click', agregarAlPozo);
  $('#btnGrabar').addEventListener('click', grabarRemate);
  $('#btnRepetirRemate').addEventListener('click', repetirUltimoRemate);
  $('#casillaVenta').addEventListener('change', (e) => localStorage.setItem('casillaVenta', e.target.value));
  $('#btnRetencionCarrera').addEventListener('click', fijarRetencionDeLaCarrera);
  $('#btnVaciarPozo').addEventListener('click', () => { Estado.pozo = []; dibujarVenta(); });

  $('#entradaCaballo').addEventListener('keydown', (e) => {
    if (e.key === 'Enter') { e.preventDefault(); $('#entradaImporte').focus(); $('#entradaImporte').select(); }
  });
  $('#entradaImporte').addEventListener('keydown', (e) => {
    if (e.key === 'Enter') { e.preventDefault(); agregarAlPozo(); }
  });

  $('#fichas').addEventListener('click', (e) => {
    const boton = e.target.closest('button');
    if (!boton) return;
    if (boton.dataset.limpiar) { $('#entradaImporte').value = ''; $('#entradaImporte').focus(); return; }
    sumarFicha(Number(boton.dataset.ficha));
  });

  $('#tablaCaballos').addEventListener('click', (e) => {
    const fila = e.target.closest('tr[data-caballo]');
    if (!fila) return;
    $('#entradaCaballo').value = fila.dataset.caballo;
    const enPozo = jugadaConCaballo(Number(fila.dataset.caballo));
    if (enPozo) $('#entradaCaballo').value = etiquetaDeJugada(enPozo);
    $('#entradaImporte').value = enPozo ? Formato.formatearEditable(enPozo.importe) : '';
    $('#entradaImporte').focus();
    $('#entradaImporte').select();
  });

  $('#tablaPozo').addEventListener('click', (e) => {
    const quitar = e.target.closest('button[data-quitar]');
    if (quitar) return quitarDelPozo(Number(quitar.dataset.quitar));
    const fila = e.target.closest('tr[data-fila]');
    if (!fila) return;
    const numero = Number(fila.dataset.fila);
    Estado.filaPozoSeleccionada = Estado.filaPozoSeleccionada === numero ? null : numero;
    const jugada = Estado.pozo.find((j) => j.numero === numero);
    if (jugada) {
      $('#entradaCaballo').value = etiquetaDeJugada(jugada);
      $('#entradaImporte').value = Formato.formatearEditable(jugada.importe);
      $('#entradaImporte').focus();
      $('#entradaImporte').select();
    }
    dibujarPozo();
  });

  // ---- boletos
  $('#carreraBoletos').addEventListener('change', () => { cargarBoletos(); cargarRemates(); });
  $('#buscarBoleto').addEventListener('input', () => { clearTimeout(temporizadorBusqueda); temporizadorBusqueda = setTimeout(cargarBoletos, 250); });
  $('#btnRefrescarBoletos').addEventListener('click', () => { cargarBoletos(); cargarRemates(); });
  $('#tablaBoletos').addEventListener('click', (e) => {
    const fila = e.target.closest('tr[data-boleto]');
    if (fila) seleccionarBoleto(fila.dataset.boleto);
  });

  // ---- carreras
  $('#tablaCarreras').addEventListener('click', (e) => {
    const fila = e.target.closest('tr[data-carrera]');
    if (!fila) return;
    Estado.carreraEnEdicion = Number(fila.dataset.carrera);
    dibujarCarreras();
  });
  $('#btnNuevaCarrera').addEventListener('click', limpiarFormularioDeCarrera);
  $('#btnGuardarCarrera').addEventListener('click', guardarCarrera);
  $('#btnGenerarCaballos').addEventListener('click', () => {
    const hasta = parseInt($('#generarHasta').value, 10);
    if (!hasta || hasta < 1 || hasta > 40) return avisar('Poné una cantidad de caballos entre 1 y 40.', 'error');
    $('#carreraCaballos').value = Array.from({ length: hasta }, (_, i) => String(i + 1)).join('\n');
  });
  $('#tablaCaballosCarrera').addEventListener('click', (e) => {
    const retirar = e.target.closest('button[data-retirar]');
    if (retirar) return retirarCaballo(Number(retirar.dataset.retirar));
    const reingresar = e.target.closest('button[data-reingresar]');
    if (reingresar) return reingresarCaballo(Number(reingresar.dataset.reingresar));
  });
  $('#btnCargarSport').addEventListener('click', cargarSport);
  $('#btnBorrarSport').addEventListener('click', borrarSport);
  $('#btnPorcentajeRematadorCarrera').addEventListener('click', fijarPorcentajeRematadorDeLaCarrera);
  $('#btnAnularCarrera').addEventListener('click', anularCarrera);
  $('#btnDeshacerAnulacion').addEventListener('click', deshacerAnulacion);
  for (let puesto = 1; puesto <= 6; puesto++) {
    $('#sport' + puesto).addEventListener('keydown', (e) => {
      if (e.key !== 'Enter') return;
      e.preventDefault();
      const siguiente = puesto < 6 ? $('#sport' + (puesto + 1)) : null;
      if (siguiente) { siguiente.focus(); siguiente.select(); }
      else if (!$('#btnCargarSport').disabled) cargarSport();
    });
  }
  $('#btnBorrarCarrera').addEventListener('click', borrarCarrera);

  // ---- pagadora
  $('#btnConsultarPago').addEventListener('click', consultarPago);
  $('#buscarPago').addEventListener('keydown', (e) => {
    if (e.key === 'Enter') { e.preventDefault(); consultarPago(); }
  });
  // Si el lector pegó más de un número, queda sólo el primero.
  $('#buscarPago').addEventListener('input', (e) => {
    const hallados = e.target.value.match(PATRON_BOLETO);
    if (hallados && hallados.length > 1) e.target.value = hallados[0];
  });

  // ---- reportes
  $('#reporteJornada').addEventListener('change', cargarCarrerasDelReporte);
  $('#btnGuardarReportes').addEventListener('click', guardarReportesDeLaJornada);
  $('#reporteCarrera').addEventListener('change', () => { actualizarVisibilidadBotonesDeTicket(); cargarPozosDelReporte(); });
  $('#btnVerPorPozoTicket').addEventListener('click', verPorPozoTicket);
  $('#btnImprimirPorPozoTermico').addEventListener('click', imprimirPorPozoTermico);
  $('#btnImprimirReporte').addEventListener('click', imprimirReporte);
  $('#btnImprimirReporteTicket').addEventListener('click', imprimirReporteTicket);
  $('#btnImprimirReporteTermico').addEventListener('click', imprimirReporteTermico);
  $('#btnExportarReporteCsv').addEventListener('click', exportarReporteCsv);
  $('#btnVerPorCajaTicket').addEventListener('click', verPorCajaTicket);
  $('#btnImprimirPorCajaTermico').addEventListener('click', imprimirPorCajaTermico);
  $('#btnVerAPagarTicket').addEventListener('click', verAPagarTicket);
  $('#btnImprimirAPagarTermico').addEventListener('click', imprimirAPagarTermico);
  $('#btnRespaldarDesdeReportes').addEventListener('click', () => conErrores(async () => {
    const resultado = await api('/admin/respaldar', { metodo: 'POST' });
    avisar(resultado.mensaje, 'ok');
  }));
  $('#tablaReportesReuniones').addEventListener('click', (e) => {
    const fila = e.target.closest('tr[data-jornada]');
    if (!fila) return;
    $('#reporteJornada').value = fila.dataset.jornada;
    cargarCarrerasDelReporte();
  });

  // ---- configuración
  $('#btnGuardarConfiguracion').addEventListener('click', guardarConfiguracion);
  $('#btnReiniciar').addEventListener('click', reiniciarDatos);
  $('#btnRespaldar').addEventListener('click', () => conErrores(async () => {
    const resultado = await api('/admin/respaldar', { metodo: 'POST' });
    avisar(resultado.mensaje, 'ok');
  }));
  $('#cfgModoImpresion').addEventListener('change', () => {
    Estado.modoImpresion = $('#cfgModoImpresion').value; // todavía sin guardar — sólo para redibujar los campos
    dibujarPreferenciaDeImpresion();
  });
  $('#btnGuardarImpresion').addEventListener('click', guardarPreferenciaDeImpresion);
  $('#pgModo').addEventListener('change', () => $('#pgTermicaCampos').classList.toggle('oculto', $('#pgModo').value !== 'termica'));
  $('#btnPgGuardarImpresion').addEventListener('click', guardarImpresionDePagadora);
  $('#btnGuardarImpresorasPorCaja').addEventListener('click', guardarImpresorasPorCaja);

  // ---- pizarra: buscador de carreras (filtra en memoria, sin pedir de nuevo)
  $('#pizarraBuscar').addEventListener('input', () => {
    Estado.pizarraFiltro = $('#pizarraBuscar').value;
    if (Estado.pizarra) dibujarPizarra(Estado.pizarra);
  });

  // ---- acciones que aparecen en varios paneles
  document.body.addEventListener('click', (e) => {
    const imprimirRemateBoton = e.target.closest('button[data-imprimir-remate]');
    if (imprimirRemateBoton) return imprimirRemate(imprimirRemateBoton.dataset.imprimirRemate);

    const imprimirBoletoBoton = e.target.closest('button[data-imprimir-boleto]');
    if (imprimirBoletoBoton) return imprimirBoleto(imprimirBoletoBoton.dataset.imprimirBoleto);

    const cancelarBoletoBoton = e.target.closest('button[data-cancelar-boleto]');
    if (cancelarBoletoBoton) return cancelarBoleto(cancelarBoletoBoton.dataset.cancelarBoleto);

    const cancelarRemateBoton = e.target.closest('button[data-cancelar-remate]');
    if (cancelarRemateBoton) return cancelarRemate(cancelarRemateBoton.dataset.cancelarRemate, cancelarRemateBoton.dataset.numeroRemate);

    const verBoletosRemateBoton = e.target.closest('button[data-ver-boletos-remate]');
    if (verBoletosRemateBoton) return alternarBoletosDeRemate(verBoletosRemateBoton.dataset.verBoletosRemate);

    const toggleCarreraPizarra = e.target.closest('[data-toggle-pizarra]');
    if (toggleCarreraPizarra) return alternarCarreraPizarra(toggleCarreraPizarra.dataset.togglePizarra);

    const pagarBoton = e.target.closest('button[data-pagar-boleto]');
    if (pagarBoton) return pagarBoleto(pagarBoton.dataset.pagarBoleto);

    if (e.target.closest('button[data-agregar-lote]')) return agregarAlLote();
    const quitarLoteBoton = e.target.closest('button[data-quitar-lote]');
    if (quitarLoteBoton) return quitarDelLote(quitarLoteBoton.dataset.quitarLote);
    if (e.target.closest('button[data-pagar-lote]')) return pagarLote();
    if (e.target.closest('button[data-vaciar-lote]')) { Estado.lotePago = []; return dibujarLote(); }

    const guardarRetencionBoton = e.target.closest('button[data-guardar-retencion]');
    if (guardarRetencionBoton) return guardarRetencion(guardarRetencionBoton.dataset.guardarRetencion, guardarRetencionBoton.dataset.inputRetencion);

    if (e.target.closest('button[data-ocultar-venta]')) { $('#ultimaVenta').classList.add('oculto'); return; }
    if (e.target.closest('button[data-cerrar-detalle]')) {
      Estado.boletoSeleccionado = null;
      $('#detalleBoleto').classList.add('oculto');
      dibujarBoletos();
    }
  });

  document.body.addEventListener('change', (e) => {
    if (e.target.id === 'chkImprimirAuto') {
      Estado.imprimirAlGrabar = e.target.checked;
      localStorage.setItem('imprimirAlGrabar', e.target.checked ? 'si' : 'no');
    }
  });

  // ---- atajos de teclado
  document.addEventListener('keydown', (e) => {
    const secciones = { '1': 'venta', '2': 'boletos', '3': 'carreras', '4': 'pagadora', '5': 'reportes', '6': 'pizarra', '7': 'configuracion' };
    if (e.altKey && secciones[e.key]) { e.preventDefault(); return irA(secciones[e.key]); }

    if (e.ctrlKey && /^[1-9]$/.test(e.key) && Estado.seccion === 'venta') {
      const fichas = Estado.configuracion?.fichas || [];
      const ficha = fichas[Number(e.key) - 1];
      if (ficha) { e.preventDefault(); sumarFicha(ficha); }
      return;
    }

    if (e.key === 'F2') {
      e.preventDefault();
      if (Estado.seccion === 'venta') grabarRemate();
      else if (Estado.seccion === 'pagadora' && Estado.pagoConsultado?.cobra) pagarBoleto(Estado.pagoConsultado.boleto.numero);
      return;
    }

    if (e.key === 'F4' && Estado.seccion === 'pagadora') { e.preventDefault(); agregarAlLote(); return; }

    if (e.key === 'F5' && Estado.seccion === 'boletos') { e.preventDefault(); cargarBoletos(); cargarRemates(); return; }

    if (e.key === 'F3') {
      e.preventDefault();
      if (Estado.seccion === 'pagadora') { $('#buscarPago').focus(); $('#buscarPago').select(); }
      else { irA('boletos'); $('#buscarBoleto').focus(); $('#buscarBoleto').select(); }
      return;
    }

    if (e.key === 'Delete' && Estado.seccion === 'venta' && Estado.filaPozoSeleccionada !== null) {
      const activo = document.activeElement;
      if (activo && ['INPUT', 'TEXTAREA', 'SELECT'].includes(activo.tagName)) return;
      e.preventDefault();
      quitarDelPozo(Estado.filaPozoSeleccionada);
      return;
    }

    if (e.key === 'Escape') {
      limpiarAviso();
      if (Estado.seccion === 'venta') {
        $('#entradaImporte').value = '';
        $('#entradaCaballo').value = '';
        Estado.filaPozoSeleccionada = null;
        dibujarPozo();
        $('#entradaCaballo').focus();
      }
    }
  });
}

let temporizadorBusqueda = null;

// --------------------------------------------------------- código de uso

// Prende/apaga, en toda la pantalla, lo que es específico de la versión
// multicasilla (ver estilos.css, ".solo-multicasilla"). No es un recorte de
// datos: el servidor sigue guardando todo igual aunque la pantalla lo tape.
function aplicarMulticasilla(habilitada) {
  document.body.classList.toggle('oculto-multicasilla', !habilitada);
}

// Mientras no haya un código de uso vigente, el servidor rechaza toda la
// API con 403 (menos "/api/licencia"). Acá se chequea antes de arrancar
// y, si hace falta, se muestra la pantalla de activación en vez del
// sistema — nada de lo demás se dibuja hasta tener un código vigente.
async function verificarCodigoDeUso() {
  const estado = await api('/licencia');
  if (estado.vigente) {
    aplicarMulticasilla(!!estado.multicasilla);
    return true;
  }

  $('#gaCodigoDeUso').classList.remove('oculto');
  $('#gaIdEquipo').value = estado.idDeEquipo || '';
  if (Estado.rol !== 'administrador') {
    // La licencia se carga sólo en la PC principal.
    $('#gaArchivoLic').closest('.campo').classList.add('oculto');
    $('#gaBtnCargarLic').classList.add('oculto');
    $('.gate-codigo-viejo').classList.add('oculto');
    $('#gaMensaje').textContent = (estado.mensaje || '') + ' Se activa desde la PC principal.';
    return false;
  }
  $('#gaMensaje').textContent = estado.mensaje || '';
  return false;
}

async function activarLicenciaDeArchivo() {
  const archivo = $('#gaArchivoLic').files[0];
  if (!archivo) { $('#gaMensaje').textContent = 'Elegí el archivo de licencia (.lic).'; return; }

  try {
    const contenido = await archivo.text();
    const resultado = await api('/licencia', { metodo: 'POST', cuerpo: { lic: contenido } });
    $('#gaCodigoDeUso').classList.add('oculto');
    aplicarMulticasilla(!!resultado.multicasilla);
    avisar(resultado.mensaje, 'ok');
    await arrancarSistema();
  } catch (error) {
    $('#gaMensaje').textContent = error.message;
  }
}

async function activarCodigoDeUso() {
  const codigo = $('#gaCodigo').value.trim();
  if (!codigo) { $('#gaMensaje').textContent = 'Escribí el código de uso.'; return; }

  try {
    const resultado = await api('/licencia', { metodo: 'POST', cuerpo: { codigo } });
    $('#gaCodigoDeUso').classList.add('oculto');
    aplicarMulticasilla(!!resultado.multicasilla);
    avisar(resultado.mensaje, 'ok');
    await arrancarSistema();
  } catch (error) {
    $('#gaMensaje').textContent = error.message;
  }
}

async function copiarIdDeEquipo() {
  const valor = $('#gaIdEquipo').value;
  if (!valor) return;
  try {
    await navigator.clipboard.writeText(valor);
    avisar('ID de equipo copiado.', 'ok');
  } catch (e) {
    $('#gaIdEquipo').select();
    avisar('No se pudo copiar solo: seleccioná el texto y copialo con Ctrl+C.', 'info');
  }
}

function conectarEventosDeGate() {
  $('#gaBtnActivar').addEventListener('click', activarCodigoDeUso);
  $('#gaCodigo').addEventListener('keydown', (e) => { if (e.key === 'Enter') { e.preventDefault(); activarCodigoDeUso(); } });
  $('#gaBtnCargarLic').addEventListener('click', activarLicenciaDeArchivo);
  $('#gaBtnCopiarId').addEventListener('click', copiarIdDeEquipo);
}

// ------------------------------------------------------------------ arranque

async function arrancarSistema() {
  try {
    await cargarTodo();
    if (Estado.rol !== 'administrador') {
      // Fuera de la PC principal: directo a la primera pestaña que le toca.
      irA(Estado.pestanas[0]);
    } else if (Estado.carreras.length === 0) {
      avisar('Bienvenido. Primero cargá las carreras y sus caballos en la sección “Carreras y sport” (Alt+3).', 'info');
      irA('carreras');
      limpiarFormularioDeCarrera();
    } else {
      $('#entradaCaballo').focus();
    }
  } catch (error) {
    avisar('No se pudo conectar con el servidor: ' + error.message, 'error');
  }
}

(async function iniciar() {
  conectarEventosDeGate();
  conectarEventosDeAcceso();
  conectarEventos();
  try {
    const acceso = await api('/acceso');
    aplicarAcceso(acceso);
    if (acceso.rol === 'ninguno') {
      $('#gaAcceso').classList.remove('oculto');
      $('#gaAccesoCodigo').focus();
      return;
    }
  } catch (error) {
    avisar('No se pudo conectar con el servidor: ' + error.message, 'error');
    return;
  }
  try {
    const vigente = await verificarCodigoDeUso();
    if (!vigente) return;
  } catch (error) {
    avisar('No se pudo conectar con el servidor: ' + error.message, 'error');
    return;
  }
  await arrancarSistema();
})();
