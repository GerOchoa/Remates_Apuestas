// =====================================================================
// Números y plata, en un solo lugar.
//
// Acá vivía el bug de "dos fichas de 5.000 dan 505.000": el importe se
// escribía en el campo con separador de miles ("5.000,00") y después se
// volvía a leer como si fuera un número suelto, con lo cual el punto se
// interpretaba distinto y el valor se multiplicaba.
//
// La regla que evita eso, y que este archivo respeta siempre:
//   * los campos EDITABLES nunca llevan separador de miles
//     (formatearEditable),
//   * la plata con separadores es sólo para MOSTRAR (formatearPlata),
//   * y parsearNumero(formatearEditable(x)) devuelve exactamente x.
// =====================================================================

const Formato = (function () {

  /** Lee lo que el operador escribió y devuelve un número. NaN si no se entiende, 0 si está vacío. */
  function parsearNumero(entrada) {
    if (typeof entrada === 'number') return entrada;
    if (entrada === null || entrada === undefined) return 0;

    let texto = String(entrada).trim().replace(/\s| |\$/g, '');
    if (texto === '') return 0;

    const negativo = texto.startsWith('-');
    if (negativo) texto = texto.slice(1);
    if (!/^[0-9.,]+$/.test(texto)) return NaN;

    const comas = (texto.match(/,/g) || []).length;
    const puntos = (texto.match(/\./g) || []).length;
    const ultimaComa = texto.lastIndexOf(',');
    const ultimoPunto = texto.lastIndexOf('.');

    if (comas > 0 && puntos > 0) {
      // Tiene los dos: el ÚLTIMO que aparece es el separador decimal.
      if (ultimaComa > ultimoPunto) texto = texto.replace(/\./g, '').replace(',', '.');
      else texto = texto.replace(/,/g, '');
    } else if (comas === 1) {
      texto = texto.replace(',', '.');           // "1234,50" -> decimal
    } else if (comas > 1) {
      texto = texto.replace(/,/g, '');           // "1,234,567" -> miles
    } else if (puntos === 1) {
      const decimales = texto.length - ultimoPunto - 1;
      // "1.000" son mil (separador de miles); "1.5" o "1.50" son decimales.
      if (decimales === 3 && ultimoPunto > 0) texto = texto.replace('.', '');
    } else if (puntos > 1) {
      texto = texto.replace(/\./g, '');          // "1.234.567" -> miles
    }

    const valor = Number(texto);
    if (!isFinite(valor)) return NaN;
    return negativo ? -valor : valor;
  }

  /** Redondeo a 2 decimales sin los errores típicos de punto flotante. */
  function redondear(valor) {
    if (!isFinite(valor)) return 0;
    return Math.round((valor + Number.EPSILON) * 100) / 100;
  }

  /**
   * Cómo se escribe un número DENTRO de un campo editable: sin separador
   * de miles, con coma decimal sólo si hace falta. Es lo que garantiza
   * que volver a leer el campo dé el mismo número.
   */
  function formatearEditable(valor) {
    const numero = redondear(typeof valor === 'number' ? valor : parsearNumero(valor));
    if (!isFinite(numero)) return '';
    if (Number.isInteger(numero)) return String(numero);
    return String(numero).replace('.', ',');
  }

  /** Plata para MOSTRAR (nunca para un campo editable): "$ 10.000,00". */
  function formatearPlata(valor) {
    const numero = redondear(typeof valor === 'number' ? valor : parsearNumero(valor));
    if (!isFinite(numero)) return '$ 0,00';
    return '$ ' + numero.toLocaleString('es-AR', { minimumFractionDigits: 2, maximumFractionDigits: 2 });
  }

  /** Números sin símbolo de moneda, para totales de cantidad. */
  function formatearNumero(valor) {
    const numero = redondear(typeof valor === 'number' ? valor : parsearNumero(valor));
    return numero.toLocaleString('es-AR', { maximumFractionDigits: 2 });
  }

  /** Suma una lista de importes cuidando el redondeo (se suma en centavos). */
  function sumar(importes) {
    const centavos = importes.reduce((acumulado, valor) => acumulado + Math.round(redondear(valor) * 100), 0);
    return centavos / 100;
  }

  function formatearPorcentaje(fraccion) {
    return formatearNumero(redondear(fraccion * 100)) + '%';
  }

  return { parsearNumero, redondear, formatearEditable, formatearPlata, formatearNumero, sumar, formatearPorcentaje };
})();

if (typeof module !== 'undefined' && module.exports) module.exports = Formato;
