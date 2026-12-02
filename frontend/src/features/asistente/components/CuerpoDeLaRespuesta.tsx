import { useRef, useState } from "react";
import { InlineAlert } from "@ars-docendi/ui";

import { BarraDeAcciones } from "./BarraDeAcciones";
import { FichaDelElemento } from "./FichaDelElemento";
import { Opciones } from "./Opciones";
import { ProcedenciaDeLosDatos } from "./ProcedenciaDeLosDatos";
import { Razonamiento } from "./Razonamiento";
import { RespuestaDeAyuda } from "./RespuestaDeAyuda";
import { TablaDeResultado } from "./TablaDeResultado";
import { TextoConVinculos } from "./TextoConVinculos";
import { tipoConFicha } from "../utils/destinos";
import type { AccionDeAyuda, EstadoDelTurno, RespuestaDelAsistente } from "../types";

interface CuerpoDeLaRespuestaProps {
  respuesta: RespuestaDelAsistente;
  /** La pregunta del turno, para el título de la tabla ampliada. */
  pregunta: string;
  onElegir: (pregunta: string) => void;
  /** The «Ninguno me sirve» / «Más detalle» button of a help list: its action and its label. */
  onAyuda?: (accion: AccionDeAyuda, etiqueta: string) => void;
  /** Cupo agotado, tope o mantenimiento: sin modelo no se ofrece «Más detalle». */
  bloqueado?: boolean;
  enVuelo: boolean;
  /** Modo debug: ver `Mensaje`. */
  debug: boolean;
  /** Mientras se edita la pregunta, la respuesta se atenúa. */
  editando: boolean;
}

/**
 * Todo lo que contesta a una pregunta, dentro de UN bloque con fondo elevado y borde
 * (asistente-respuestas-con-vinculos, D7): texto, ficha o tabla, opciones, pie, procedencia y
 * barra de acciones.
 */
export function CuerpoDeLaRespuesta({
  respuesta,
  pregunta,
  onElegir,
  onAyuda,
  bloqueado = false,
  enVuelo,
  debug,
  editando,
}: CuerpoDeLaRespuestaProps) {
  // La vista ampliada de la tabla es controlada desde ACÁ, no desde `TablaDeResultado` (design.md
  // D6 de asistente-rediseno-v3, ARS-146 §5): el disparador vive en `BarraDeAcciones`, así que el
  // estado tiene que vivir en el ancestro común de las dos.
  const [ampliado, setAmpliado] = useState(false);
  const [exportar, setExportar] = useState<(() => void) | null>(null);
  // A dónde vuelve el foco cuando la vista ampliada se contrae desde adentro
  // (Escape o «Contraer»): el disparador es un ícono de `BarraDeAcciones`, no
  // el botón propio que `TablaDeResultado` deja de dibujar en modo controlado.
  const ampliarBotonRef = useRef<HTMLButtonElement>(null);

  function alCambiarAmpliado(valor: boolean) {
    setAmpliado(valor);
    if (!valor) ampliarBotonRef.current?.focus();
  }

  // CON FICHA, la ficha lleva el enlace y el texto no lleva chips; la tabla de una fila no se
  // repite debajo pero sigue montada —oculta— para que «Ampliar tabla» y «Exportar a CSV» sigan
  // funcionando (D3).
  const principal =
    respuesta.principal && tipoConFicha(respuesta.principal.tipo) ? respuesta.principal : null;

  return (
    <div
      className={
        editando
          ? "adoc-asistente-respuesta adoc-asistente-respuesta--editando"
          : "adoc-asistente-respuesta"
      }
    >
      <span className="adoc-asistente-quien">Asistente:</span>

      {respuesta.preguntaInterpretada && (
        // Solo llega cuando difiere de lo que se escribió, así que mostrarla nunca es ruido: es el
        // asistente diciendo cómo entendió la pregunta.
        <p className="adoc-asistente-interpretada">
          Entendí: <em>{respuesta.preguntaInterpretada}</em>
        </p>
      )}

      {respuesta.ayuda ? (
        // A help turn draws its own text, card and links (asistente-centro-de-ayuda, D8).
        <RespuestaDeAyuda
          respuesta={respuesta}
          ayuda={respuesta.ayuda}
          onAyuda={onAyuda}
          bloqueado={bloqueado}
          enVuelo={enVuelo}
        />
      ) : (
        <MarcoDelEstado estado={respuesta.estado}>
          <TextoConVinculos
            texto={respuesta.respuesta}
            vinculos={principal ? [] : (respuesta.vinculosDelTexto ?? [])}
          />
        </MarcoDelEstado>
      )}

      {principal && <FichaDelElemento principal={principal} />}

      <TablaDeResultado
        columnas={respuesta.columnas}
        filas={respuesta.filas}
        truncado={respuesta.truncado}
        vinculos={respuesta.vinculos}
        hilo={respuesta.hilo}
        pregunta={pregunta}
        soloAmpliada={principal !== null}
        ampliado={ampliado}
        onAmpliarChange={alCambiarAmpliado}
        // `setExportar(fn)` A SECAS, NO: `useState` interpreta un valor función como la forma
        // "actualizador" (`(prev) => next`) y la LLAMARÍA en vez de guardarla, dejando `exportar`
        // en lo que sea que esa llamada devuelva (nada: `exportar` no devuelve nada).
        onExportarDisponible={(fn) => setExportar(() => fn)}
      />

      <Opciones opciones={respuesta.opciones} onElegir={onElegir} deshabilitado={enVuelo} />

      {((debug && respuesta.razonamiento) || respuesta.sql) && (
        // El pie: lo que se puede desplegar a pedido, después de todo lo que hay que leer.
        <div className="adoc-asistente-pie">
          <Razonamiento razonamiento={respuesta.razonamiento} debug={debug} />

          {respuesta.sql && (
            // Solo llega con `asistente.ver_consulta`. Que esté acá no es
            // transparencia gratuita: el WHERE de una consulta generada puede
            // llevar un documento, y por eso quien la ve pasó por un permiso.
            <details className="adoc-asistente-sql">
              <summary>Ver la consulta</summary>
              <pre>{respuesta.sql}</pre>
            </details>
          )}
        </div>
      )}

      <ProcedenciaDeLosDatos origenes={respuesta.origenes ?? []} />

      <BarraDeAcciones
        texto={respuesta.respuesta}
        onExportar={exportar}
        onAmpliar={() => alCambiarAmpliado(true)}
        ampliarBotonRef={ampliarBotonRef}
        claveDeRetroalimentacion={respuesta.claveDeRetroalimentacion}
      />
    </div>
  );
}

/** Envuelve el texto según el estado. EL DEGRADADO SE MUESTRA COMO ESTADO Y NO COMO ERROR. */
function MarcoDelEstado({
  estado,
  children,
}: {
  estado: EstadoDelTurno;
  children: React.ReactNode;
}) {
  if (estado === "servicio_degradado") {
    return (
      <InlineAlert severity="warning" title="El asistente no está disponible ahora">
        {children}
      </InlineAlert>
    );
  }

  if (estado === "necesita_aclaracion") {
    return (
      <InlineAlert severity="info" title="Necesito que precises algo">
        {children}
      </InlineAlert>
    );
  }

  return <>{children}</>;
}
