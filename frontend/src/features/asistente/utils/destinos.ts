import { rutaDetalleSolicitud } from "../../aulas/rutas";
import { rutaArticulo } from "../../ayuda/rutas";

/** De un tipo de recurso a dónde se lo ve. EL BACKEND NO MANDA RUTAS. */
export interface DestinoDelVinculo {
  /** A dónde navega. */
  ruta: (id: string) => string;
  /** Cómo se nombra el recurso en el nombre accesible del enlace. */
  sustantivo: string;
}

const DESTINOS: Record<string, DestinoDelVinculo> = {
  // El tipo lo elige el adaptador del backend; acá sólo se lo traduce. Tiene que
  // coincidir con `VinculosDeDesignaciones.TipoDelPedido`.
  "pedido-designacion": {
    ruta: (id) => `/designaciones/pedidos/${id}`,
    sustantivo: "trámite",
  },
  // `VinculosDePersonas.TipoDeLaPersona`: el Host sólo lo manda a quien puede abrir esa persona.
  persona: {
    ruta: (id) => `/personas/${id}`,
    sustantivo: "perfil de",
  },
  // `VinculosDeAulas.TipoDeLaSolicitud`.
  "solicitud-reserva-aula": {
    ruta: rutaDetalleSolicitud,
    sustantivo: "detalle de la solicitud",
  },
  // A Help Center article; the id is `"<modulo>/<articulo>"`. The anchor is not part of the id:
  // whoever builds the link adds it with `rutaDeArticuloDeAyuda`.
  "articulo-ayuda": {
    ruta: (id) => rutaDeArticuloDeAyuda(id) ?? "",
    sustantivo: "artículo de ayuda",
  },
};

/** `<modulo>/<articulo>` in lower case, as the backend sends it; any other shape is not an article. */
const ID_DE_ARTICULO = /^([a-z0-9-]+)\/([a-z0-9-]+)$/;
/** `paso-3` or `preguntas-frecuentes`: only what the Help Center uses as an element id. */
const ANCLA = /^[a-z0-9-]+$/;

/**
 * The URL of a Help Center article, with the best fragment's anchor when there is one. Returns
 * `null` when the id is not shaped `<modulo>/<articulo>`: with no route no link is drawn.
 */
export function rutaDeArticuloDeAyuda(id: string, ancla?: string | null): string | null {
  const partes = ID_DE_ARTICULO.exec(id);
  if (!partes) return null;

  const ruta = rutaArticulo(partes[1], partes[2]);
  return ancla && ANCLA.test(ancla) ? `${ruta}#${ancla}` : ruta;
}

/** El destino de un tipo, o `undefined` si este cliente no lo conoce. */
export function destinoDe(tipo: string): DestinoDelVinculo | undefined {
  return Object.hasOwn(DESTINOS, tipo) ? DESTINOS[tipo] : undefined;
}

/** Los tipos de principal que este cliente sabe dibujar como ficha. */
const TIPOS_CON_FICHA = new Set(["pedido-designacion", "persona"]);

export function tipoConFicha(tipo: string): boolean {
  return TIPOS_CON_FICHA.has(tipo) && destinoDe(tipo) !== undefined;
}
