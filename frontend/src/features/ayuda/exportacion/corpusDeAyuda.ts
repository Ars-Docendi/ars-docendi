import type { ContenidoAyuda, NotaAyuda } from "../tipos";
import { idPaso, rutaArticulo } from "../utils/rutas";

/**
 * Copy of the Help Center content consumed by the Assistant backend. Images are
 * excluded. Every key is written by hand in a fixed order so the output is
 * deterministic: regenerating without content changes produces no diff.
 */
export interface CorpusDeAyuda {
  modulos: ModuloDelCorpus[];
  articulos: ArticuloDelCorpus[];
}

export interface ModuloDelCorpus {
  slug: string;
  titulo: string;
  permisos: string[];
}

export interface ArticuloDelCorpus {
  slug: string;
  moduloSlug: string;
  titulo: string;
  /** Article route; a step anchor is `#paso-N` and the FAQ anchor is `#preguntas-frecuentes`. */
  ruta: string;
  resumen: string;
  introduccion: string;
  permisos: string[];
  palabrasClave: string[];
  pasos: PasoDelCorpus[];
  despues: DespuesDelCorpus | null;
  preguntas: PreguntaDelCorpus[];
}

export interface PasoDelCorpus {
  /** Step anchor (`paso-N`, 1-based), the same id the Help Center renders. */
  ancla: string;
  titulo: string;
  cuerpo: string;
  nota: NotaDelCorpus | null;
}

export interface NotaDelCorpus {
  tipo: string;
  titulo?: string;
  cuerpo: string;
}

export interface DespuesDelCorpus {
  titulo: string;
  cuerpo: string;
  vinetas: { termino: string; descripcion: string }[];
}

export interface PreguntaDelCorpus {
  pregunta: string;
  respuesta: string;
}

function nota(origen: NotaAyuda | undefined): NotaDelCorpus | null {
  if (!origen) return null;
  return origen.titulo === undefined
    ? { tipo: origen.tipo, cuerpo: origen.cuerpo }
    : { tipo: origen.tipo, titulo: origen.titulo, cuerpo: origen.cuerpo };
}

/** Permission lists are copied verbatim: an empty list stays empty. */
export function exportarCorpusDeAyuda(contenido: ContenidoAyuda): CorpusDeAyuda {
  return {
    modulos: contenido.modulos.map((m) => ({
      slug: m.slug,
      titulo: m.titulo,
      permisos: [...m.permisos],
    })),
    articulos: contenido.articulos.map((a) => ({
      slug: a.slug,
      moduloSlug: a.moduloSlug,
      titulo: a.titulo,
      ruta: rutaArticulo(a.moduloSlug, a.slug),
      resumen: a.resumen,
      introduccion: a.introduccion,
      permisos: [...a.permisos],
      palabrasClave: [...(a.palabrasClave ?? [])],
      pasos: a.pasos.map((p, i) => ({
        ancla: idPaso(i + 1),
        titulo: p.titulo,
        cuerpo: p.cuerpo,
        nota: nota(p.nota),
      })),
      despues: a.despues
        ? {
            titulo: a.despues.titulo,
            cuerpo: a.despues.cuerpo,
            vinetas: (a.despues.viñetas ?? []).map((v) => ({
              termino: v.termino,
              descripcion: v.descripcion,
            })),
          }
        : null,
      preguntas: (a.preguntas ?? []).map((q) => ({
        pregunta: q.pregunta,
        respuesta: q.respuesta,
      })),
    })),
  };
}

/** Exact text of the committed file: two-space indentation and a trailing newline. */
export function serializarCorpusDeAyuda(corpus: CorpusDeAyuda): string {
  return `${JSON.stringify(corpus, null, 2)}\n`;
}

function clave(a: ArticuloDelCorpus): string {
  return `${a.moduloSlug}/${a.slug}`;
}

/**
 * Compares the committed snapshot with what the current articles generate and
 * names every stale article, every article added in TypeScript and missing from
 * the snapshot, and every article removed from TypeScript but still in the snapshot.
 */
export function diferenciasDelCorpus(versionado: CorpusDeAyuda, generado: CorpusDeAyuda): string[] {
  const diferencias: string[] = [];
  const enSnapshot = new Map(versionado.articulos.map((a) => [clave(a), a]));
  const enContenido = new Map(generado.articulos.map((a) => [clave(a), a]));

  for (const [k, a] of enContenido) {
    const previo = enSnapshot.get(k);
    if (!previo) diferencias.push(`Article added without regenerating the snapshot: ${k}`);
    else if (JSON.stringify(previo) !== JSON.stringify(a))
      diferencias.push(`Stale article in the snapshot: ${k}`);
  }
  for (const k of enSnapshot.keys()) {
    if (!enContenido.has(k))
      diferencias.push(`Article removed from the content but still in the snapshot: ${k}`);
  }
  if (JSON.stringify(versionado.modulos) !== JSON.stringify(generado.modulos))
    diferencias.push("The snapshot modules do not match the content modules.");

  const mismoOrden =
    JSON.stringify([...enSnapshot.keys()]) === JSON.stringify([...enContenido.keys()]);
  if (diferencias.length === 0 && !mismoOrden)
    diferencias.push("The snapshot article order does not match the content order.");
  return diferencias;
}
