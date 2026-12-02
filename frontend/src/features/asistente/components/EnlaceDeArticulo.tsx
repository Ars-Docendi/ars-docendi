import type { ReactNode } from "react";
import { Link } from "react-router-dom";

import { fileTextIcon } from "../../../app/shell/icons";
import { rutaDeArticuloDeAyuda } from "../utils/destinos";
import type { ArticuloDeAyuda } from "../types";

interface EnlaceDeArticuloProps {
  articulo: ArticuloDeAyuda;
  /** Extra actions at the end of the row, e.g. «Más detalle». */
  acciones?: ReactNode;
}

/**
 * A candidate article after the first: its title as a link, and its module. It is a plain row
 * and not a chip: the candidates are an answer, never a suggestion (asistente-superficie-frontend).
 */
export function EnlaceDeArticulo({ articulo, acciones }: EnlaceDeArticuloProps) {
  const ruta = rutaDeArticuloDeAyuda(articulo.id, articulo.ancla);

  return (
    <li className="adoc-asistente-articulo">
      <span className="adoc-asistente-articulo-icono" aria-hidden="true">
        {fileTextIcon}
      </span>

      <span className="adoc-asistente-articulo-titulos">
        {ruta ? (
          <Link className="adoc-asistente-articulo-enlace" to={ruta} data-vinculo-del-asistente="">
            {articulo.titulo}
          </Link>
        ) : (
          <span className="adoc-asistente-articulo-enlace">{articulo.titulo}</span>
        )}
        <span className="adoc-asistente-articulo-modulo"> · {articulo.modulo}</span>
      </span>

      {acciones}
    </li>
  );
}
