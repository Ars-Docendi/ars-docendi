import type { ReactNode } from "react";
import { Link } from "react-router-dom";

import { arrowRightIcon, fileTextIcon } from "../../../app/shell/icons";
import { rutaDeArticuloDeAyuda } from "../utils/destinos";
import type { ArticuloDeAyuda } from "../types";

interface FichaDeArticuloProps {
  articulo: ArticuloDeAyuda;
  /** Extra actions next to «Abrir artículo», e.g. «Más detalle». */
  acciones?: ReactNode;
}

/**
 * The card of a help article: the same markup family as `FichaDelElemento` (`adoc-asistente-ficha*`)
 * so it looks like every other answer card. «Abrir artículo» is a link carrying
 * `data-vinculo-del-asistente`, so following it closes the assistant and offers
 * «Volver a la conversación» like any other answer link (asistente-centro-de-ayuda, D8).
 */
export function FichaDeArticulo({ articulo, acciones }: FichaDeArticuloProps) {
  const ruta = rutaDeArticuloDeAyuda(articulo.id, articulo.ancla);

  // `div` and not `header`/`footer`: inside the modal the ui-lib and `asistente.css` style those
  // elements as the modal's own header and footer.
  return (
    <article className="adoc-asistente-ficha">
      <div className="adoc-asistente-ficha-cabecera">
        <span className="adoc-asistente-ficha-icono" aria-hidden="true">
          {fileTextIcon}
        </span>

        <div className="adoc-asistente-ficha-titulos">
          <span className="adoc-asistente-ficha-eyebrow">Artículo de ayuda</span>
          <p className="adoc-asistente-ficha-titulo">{articulo.titulo}</p>
        </div>
      </div>

      <dl className="adoc-asistente-ficha-datos">
        <div className="adoc-asistente-ficha-dato">
          <dt>Módulo</dt>
          <dd>{articulo.modulo}</dd>
        </div>
      </dl>

      <div className="adoc-asistente-ficha-pie">
        {ruta && (
          <Link className="adoc-asistente-ficha-abrir" to={ruta} data-vinculo-del-asistente="">
            Abrir artículo
            <span className="adoc-asistente-ficha-flecha" aria-hidden="true">
              {arrowRightIcon}
            </span>
          </Link>
        )}
        {acciones}
      </div>
    </article>
  );
}
