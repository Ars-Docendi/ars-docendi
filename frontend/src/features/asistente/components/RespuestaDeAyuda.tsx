import { Button } from "@ars-docendi/ui";
import { Link } from "react-router-dom";

import { RUTA_AYUDA } from "../../ayuda/rutas";
import { EnlaceDeArticulo } from "./EnlaceDeArticulo";
import { FichaDeArticulo } from "./FichaDeArticulo";
import { TextoConVinculos } from "./TextoConVinculos";
import type {
  AccionDeAyuda,
  ArticuloDeAyuda,
  AyudaDelTurno,
  RespuestaDelAsistente,
} from "../types";

/** Candidates shown after the first card: the backend sends at most three in all. */
const CANDIDATOS_CON_ENLACE = 2;

interface RespuestaDeAyudaProps {
  respuesta: RespuestaDelAsistente;
  ayuda: AyudaDelTurno;
  /** Absent when the list is no longer the thread's list: no button is drawn. */
  onAyuda?: (accion: AccionDeAyuda, etiqueta: string) => void;
  /** The actor cannot ask the model right now (quota, cap, maintenance). */
  bloqueado: boolean;
  enVuelo: boolean;
}

/**
 * Everything a help turn answers (asistente-centro-de-ayuda, D8/D9). What each `resultado` draws:
 *
 * - `articulos`: the server-built text, the first article as a card, the others as links, one
 *   «Más detalle» per article and «Ninguno me sirve».
 * - `sin_articulo`: the fixed text, a link to the Help Center home and «Buscar en los datos», which
 *   asks the original question again as a data question.
 * - `descartada`, `detalle_no_disponible`: the fixed text and a link to the Help Center home.
 * - `detalle`: the article's verbatim text, the model prose under «Redactado por el modelo», then
 *   the card.
 * - `detalle_sin_respuesta`: the fixed sentence, the verbatim text and the card; no prose.
 *
 * The offers are DERIVED from `resultado`: there are no boolean fields to read.
 */
export function RespuestaDeAyuda({
  respuesta,
  ayuda,
  onAyuda,
  bloqueado,
  enVuelo,
}: RespuestaDeAyudaProps) {
  const [primero, ...otros] = ayuda.articulos;

  switch (ayuda.resultado) {
    case "articulos": {
      const ofrece = onAyuda !== undefined;
      // «Más detalle» costs a model call: never offered without quota or while blocked. The exit
      // stays: without quota the backend answers it with the fixed text and charges nothing.
      const conDetalle = ofrece && !bloqueado && respuesta.cupoRestante !== 0;

      const detalleDe = (articulo: ArticuloDeAyuda) =>
        conDetalle ? (
          <Button
            variant="ghost"
            size="sm"
            disabled={enVuelo}
            // The visible text is «Más detalle»; the name carries the title so three buttons of
            // the same list are told apart.
            aria-label={`Más detalle: ${articulo.titulo}`}
            onClick={() =>
              onAyuda?.(
                { accion: "mas_detalle", articulo: articulo.id },
                `Más detalle: ${articulo.titulo}`,
              )
            }
          >
            Más detalle
          </Button>
        ) : undefined;

      return (
        <>
          <TextoConVinculos texto={respuesta.respuesta} vinculos={[]} />

          {primero && <FichaDeArticulo articulo={primero} acciones={detalleDe(primero)} />}

          {otros.length > 0 && (
            <ul className="adoc-asistente-articulos">
              {otros.slice(0, CANDIDATOS_CON_ENLACE).map((articulo) => (
                <EnlaceDeArticulo
                  key={articulo.id}
                  articulo={articulo}
                  acciones={detalleDe(articulo)}
                />
              ))}
            </ul>
          )}

          {ofrece && (
            <div className="adoc-asistente-articulos-salida">
              <Button
                variant="secondary"
                size="sm"
                disabled={enVuelo}
                onClick={() => onAyuda?.({ accion: "ninguno_me_sirve" }, "Ninguno me sirve")}
              >
                Ninguno me sirve
              </Button>
            </div>
          )}
        </>
      );
    }

    case "detalle":
      return (
        <>
          {ayuda.textoDelArticulo && (
            <TextoConVinculos texto={ayuda.textoDelArticulo} vinculos={[]} />
          )}

          <div className="adoc-asistente-redactado">
            {/* Real text and not colour alone: it is what tells the reader this prose was
                written by the model and the text above was not. */}
            <p className="adoc-asistente-redactado-rotulo">Redactado por el modelo</p>
            <TextoConVinculos texto={respuesta.respuesta} vinculos={[]} />
          </div>

          {primero && <FichaDeArticulo articulo={primero} />}
        </>
      );

    case "detalle_sin_respuesta":
      return (
        <>
          <TextoConVinculos texto={respuesta.respuesta} vinculos={[]} />

          {ayuda.textoDelArticulo && (
            <TextoConVinculos texto={ayuda.textoDelArticulo} vinculos={[]} />
          )}

          {primero && <FichaDeArticulo articulo={primero} />}
        </>
      );

    default: {
      // `sin_articulo`, `descartada`, `detalle_no_disponible` and anything this client does not
      // know yet: the text, plus the home link only when the backend asks for it. A miss also
      // offers to look in the data, which costs a model call like any data question.
      const buscaEnLosDatos =
        ayuda.resultado === "sin_articulo" &&
        onAyuda !== undefined &&
        !bloqueado &&
        respuesta.cupoRestante !== 0;

      return (
        <>
          <TextoConVinculos texto={respuesta.respuesta} vinculos={[]} />

          {buscaEnLosDatos && (
            <div className="adoc-asistente-articulos-salida">
              <Button
                variant="secondary"
                size="sm"
                disabled={enVuelo}
                onClick={() => onAyuda?.({ accion: "ninguno_me_sirve" }, "Buscar en los datos")}
              >
                Buscar en los datos
              </Button>
            </div>
          )}

          {ayuda.enlaceAlCentro && (
            <div className="adoc-asistente-articulos-salida">
              <Link
                className="adoc-asistente-articulo-enlace"
                to={RUTA_AYUDA}
                data-vinculo-del-asistente=""
              >
                Ir al Centro de ayuda
              </Link>
            </div>
          )}
        </>
      );
    }
  }
}
