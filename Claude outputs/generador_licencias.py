#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
Generador de licencias — Remates
=================================

Herramienta APARTE para generar los archivos de licencia (".lic") que
atan la aplicación a UNA PC puntual (por su "ID de equipo", que se
calcula a partir del MachineGuid de Windows). No se distribuye con el
sistema: la usa sólo el desarrollador.

No necesita NINGÚN paquete externo — sólo Python 3 (biblioteca
estándar: hashlib, secrets, json, base64). Pensado para poder correr
también en Pydroid (Android) o en una PC sin .NET instalado.

Cómo se firma
-------------
Cada licencia se firma con ECDSA sobre la curva NIST P-256 (la misma
que entiende System.Security.Cryptography.ECDsa de .NET). La clave
PRIVADA la genera y guarda este script en "clave_privada.json" — ESE
ARCHIVO NO SE COMPARTE NUNCA, ni con el cliente ni en el repositorio:
es lo único que permite fabricar licencias válidas. La aplicación sólo
lleva la clave PÚBLICA (la contraparte, sin la cual no se puede
firmar, sólo verificar), incrustada en
"src/Remates.Dominio/LicenciaDeEquipo.cs".

Si se pierde "clave_privada.json" no hay forma de recuperarlo: hay que
generar un par nuevo (con --forzar) y volver a compilar la aplicación
con la clave pública nueva — las licencias ya entregadas con la clave
vieja dejan de sellar correctamente contra el código nuevo.

Formato v1 / v2 (características extra)
----------------------------------------
Una licencia "pelada" (sin --caracteristicas) sigue siendo v1, byte a
byte igual que siempre: { v:1, equipo, expira, serie, firma }, firmada
sobre "v|equipo|expira|serie". Esto es lo que usa la mayoría de los
clientes y no cambia.

Si se pasa --caracteristicas (por ejemplo, "multicasilla"), la licencia
sale v2: { v:2, equipo, expira, serie, firma, caracteristicas }, firmada
sobre "v|equipo|expira|serie|caracteristicas" (con las características
YA puestas adentro de lo firmado, así que el cliente no puede agregarse
una característica editando el archivo a mano sin romper la firma).
Las licencias v1 ya entregadas siguen validando igual que siempre — la
aplicación acepta ambas versiones.

Uso
---
  1) Una sola vez, al preparar todo esto (ya se hizo si te entregaron
     "clave_privada.json" junto con este script):

       python3 generador_licencias.py generar-claves

  2) Para cada cliente/PC, pedile el "ID de equipo" que la aplicación
     muestra en la pantalla de activación, y generá su licencia:

       python3 generador_licencias.py nueva --equipo "XXXX-XXXX-XXXX" --dias 365
       python3 generador_licencias.py nueva --equipo "XXXX-XXXX-XXXX" --hasta 2027-12-31

     Esto crea un archivo "licencia-XXXX-XXXX-XXXX.lic" para mandarle
     al cliente (por mail, WhatsApp, pendrive...). Lo carga desde la
     pantalla de activación, con el botón "Elegir archivo de licencia".

  3) Para sumarle multicasilla a un cliente (nuevo o ya activado con
     una licencia v1 — la nueva simplemente reemplaza a la vieja):

       python3 generador_licencias.py nueva --equipo "XXXX-XXXX-XXXX" --dias 365 --caracteristicas multicasilla
"""

import argparse
import base64
import hashlib
import json
import os
import secrets
import sys
from datetime import date, timedelta

# --------------------------------------------------------------- NIST P-256
# Los mismos parámetros que usa .NET con ECCurve.NamedCurves.nistP256.
_P = 0xFFFFFFFF00000001000000000000000000000000FFFFFFFFFFFFFFFFFFFFFFFF
_A = _P - 3
_B = 0x5AC635D8AA3A93E7B3EBBD55769886BC651D06B0CC53B0F63BCE3C3E27D2604B
_GX = 0x6B17D1F2E12C4247F8BCE6E563A440F277037D812DEB33A0F4A13945D898C296
_GY = 0x4FE342E2FE1A7F9B8EE7EB4A7C0F9E162BCE33576B315ECECBB6406837BF51F5
_N = 0xFFFFFFFF00000000FFFFFFFFFFFFFFFFBCE6FAADA7179E84F3B9CAC2FC632551
_G = (_GX, _GY)

VERSION_DE_FORMATO = 1          # licencia "pelada", sin características — no toca esto.
VERSION_CON_CARACTERISTICAS = 2  # sólo cuando se pasa --caracteristicas.


def _inv(x, m):
    return pow(x, -1, m)


def _doblar(p):
    if p is None:
        return None
    x, y = p
    if y == 0:
        return None
    l = ((3 * x * x + _A) * _inv(2 * y, _P)) % _P
    x3 = (l * l - 2 * x) % _P
    y3 = (l * (x - x3) - y) % _P
    return (x3, y3)


def _sumar(p, q):
    if p is None:
        return q
    if q is None:
        return p
    x1, y1 = p
    x2, y2 = q
    if x1 == x2:
        if (y1 + y2) % _P == 0:
            return None
        return _doblar(p)
    l = ((y2 - y1) * _inv((x2 - x1) % _P, _P)) % _P
    x3 = (l * l - x1 - x2) % _P
    y3 = (l * (x1 - x3) - y1) % _P
    return (x3, y3)


def _multiplicar(k, p):
    resultado = None
    base = p
    while k > 0:
        if k & 1:
            resultado = _sumar(resultado, base)
        base = _doblar(base)
        k >>= 1
    return resultado


def generar_par_de_claves():
    """Devuelve (privada, publica) — publica es (x, y), ambos enteros."""
    d = secrets.randbelow(_N - 1) + 1
    q = _multiplicar(d, _G)
    return d, q


def _firmar(privada: int, mensaje: bytes) -> bytes:
    """Firma ECDSA/SHA-256 en formato "crudo" r||s (64 bytes) — el mismo
    que usa .NET por defecto (IEEE P1363), sin envoltorio ASN.1/DER."""
    z = int.from_bytes(hashlib.sha256(mensaje).digest(), "big")
    while True:
        k = secrets.randbelow(_N - 1) + 1
        x1, _y1 = _multiplicar(k, _G)
        r = x1 % _N
        if r == 0:
            continue
        s = (_inv(k, _N) * (z + r * privada)) % _N
        if s == 0:
            continue
        return r.to_bytes(32, "big") + s.to_bytes(32, "big")


# --------------------------------------------------------------- comandos

RUTA_CLAVE_PRIVADA = os.path.join(os.path.dirname(os.path.abspath(__file__)), "clave_privada.json")


def comando_generar_claves(args):
    if os.path.exists(RUTA_CLAVE_PRIVADA) and not args.forzar:
        print(f"Ya existe {RUTA_CLAVE_PRIVADA} — no se tocó.")
        print("Si de verdad querés generar un par NUEVO (OJO: invalida las licencias ya entregadas,")
        print("y hay que recompilar la aplicación con la clave pública nueva), repetí con --forzar.")
        sys.exit(1)

    d, q = generar_par_de_claves()
    with open(RUTA_CLAVE_PRIVADA, "w", encoding="utf-8") as f:
        json.dump({"d": hex(d)}, f, indent=2)

    print(f"Clave privada guardada en: {RUTA_CLAVE_PRIVADA}")
    print("GUARDALA A BUEN RESGUARDO (un pendrive aparte, por ejemplo) y NO LA COMPARTAS NUNCA:")
    print("es lo único que permite fabricar licencias nuevas.")
    print()
    print("Clave pública (pegar en LicenciaDeEquipo.cs, en Remates.Dominio):")
    print(f'    ClavePublicaX = "{q[0]:064x}",')
    print(f'    ClavePublicaY = "{q[1]:064x}",')


def comando_nueva(args):
    if not os.path.exists(RUTA_CLAVE_PRIVADA):
        print(f"No encontré {RUTA_CLAVE_PRIVADA}. Corré primero: python3 generador_licencias.py generar-claves")
        sys.exit(1)
    with open(RUTA_CLAVE_PRIVADA, "r", encoding="utf-8") as f:
        privada = int(json.load(f)["d"], 16)

    if args.hasta:
        expira = date.fromisoformat(args.hasta)
    elif args.dias:
        expira = date.today() + timedelta(days=args.dias)
    else:
        print("Indicá --dias N o --hasta AAAA-MM-DD.")
        sys.exit(1)

    equipo = args.equipo.strip()
    if not equipo:
        print("Falta --equipo: el ID de equipo que muestra la pantalla de activación.")
        sys.exit(1)

    # Normalizada: en minúsculas, sin espacios de más, separada por comas —
    # así "Multicasilla, " y "multicasilla" firman exactamente lo mismo.
    caracteristicas = ",".join(
        sorted(c.strip().lower() for c in (args.caracteristicas or "").split(",") if c.strip())
    )
    version = VERSION_CON_CARACTERISTICAS if caracteristicas else VERSION_DE_FORMATO

    serie = secrets.token_hex(8)
    expira_texto = expira.strftime("%Y-%m-%d")
    if version == VERSION_DE_FORMATO:
        mensaje = f"{version}|{equipo}|{expira_texto}|{serie}".encode("utf-8")
    else:
        mensaje = f"{version}|{equipo}|{expira_texto}|{serie}|{caracteristicas}".encode("utf-8")
    firma = _firmar(privada, mensaje)

    licencia = {
        "v": version,
        "equipo": equipo,
        "expira": expira_texto,
        "serie": serie,
        "firma": base64.b64encode(firma).decode("ascii"),
    }
    if version != VERSION_DE_FORMATO:
        licencia["caracteristicas"] = caracteristicas

    nombre_archivo = args.salida or f"licencia-{equipo}.lic"
    with open(nombre_archivo, "w", encoding="utf-8") as f:
        json.dump(licencia, f, ensure_ascii=False)

    print(f"Listo: {nombre_archivo}")
    print(f"  Equipo: {equipo}")
    print(f"  Válida hasta el {expira.strftime('%d/%m/%Y')} (inclusive)")
    if caracteristicas:
        print(f"  Características: {caracteristicas}")
    print("Mandale ese archivo al cliente para que lo cargue en la pantalla de activación.")


def principal():
    raiz = argparse.ArgumentParser(description="Generador de licencias — Remates")
    sub = raiz.add_subparsers(dest="comando", required=True)

    p1 = sub.add_parser("generar-claves", help="Genera el par de claves (una sola vez).")
    p1.add_argument("--forzar", action="store_true", help="Sobrescribe una clave privada ya existente.")
    p1.set_defaults(funcion=comando_generar_claves)

    p2 = sub.add_parser("nueva", help="Genera una licencia .lic para un equipo puntual.")
    p2.add_argument("--equipo", required=True, help='ID de equipo mostrado en la app, p.ej. "XXXX-XXXX-XXXX".')
    p2.add_argument("--dias", type=int, help="Días de vigencia desde hoy.")
    p2.add_argument("--hasta", help="Fecha de vencimiento AAAA-MM-DD (en vez de --dias).")
    p2.add_argument("--caracteristicas", help='Funciones extra separadas por coma (hoy: "multicasilla"). Si se omite, genera una licencia v1 igual que siempre.')
    p2.add_argument("--salida", help="Nombre del archivo .lic a crear (por defecto, licencia-<equipo>.lic).")
    p2.set_defaults(funcion=comando_nueva)

    args = raiz.parse_args()
    args.funcion(args)


if __name__ == "__main__":
    principal()
