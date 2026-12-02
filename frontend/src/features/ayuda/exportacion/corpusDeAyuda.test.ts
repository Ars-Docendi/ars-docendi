/// <reference types="node" />
import { existsSync, readFileSync, writeFileSync } from "node:fs";
import { dirname, resolve } from "node:path";
import { fileURLToPath } from "node:url";
import { describe, expect, it } from "vitest";

import { CONTENIDO } from "../contenido";
import type { ContenidoAyuda } from "../tipos";
import {
  diferenciasDelCorpus,
  exportarCorpusDeAyuda,
  serializarCorpusDeAyuda,
  type CorpusDeAyuda,
} from "./corpusDeAyuda";

const SNAPSHOT = resolve(
  dirname(fileURLToPath(import.meta.url)),
  "../../../../../backend/src/Modules.Asistente/Recursos/centro-de-ayuda.json",
);

describe("snapshot del Centro de ayuda para el Asistente", () => {
  it("coincide con los artículos de TypeScript (regenerar con ACTUALIZAR_AYUDA=1)", () => {
    const generado = exportarCorpusDeAyuda(CONTENIDO);
    const texto = serializarCorpusDeAyuda(generado);

    if (process.env.ACTUALIZAR_AYUDA === "1") {
      writeFileSync(SNAPSHOT, texto);
      return;
    }

    expect(
      existsSync(SNAPSHOT),
      "Falta centro-de-ayuda.json: generarlo con ACTUALIZAR_AYUDA=1 pnpm --filter frontend test:run corpusDeAyuda",
    ).toBe(true);
    const diferencias = diferenciasDelCorpus(
      JSON.parse(readFileSync(SNAPSHOT, "utf8")) as CorpusDeAyuda,
      generado,
    );
    expect(
      diferencias,
      `El snapshot está desactualizado. Regenerarlo con ACTUALIZAR_AYUDA=1 pnpm --filter frontend test:run corpusDeAyuda\n${diferencias.join("\n")}`,
    ).toEqual([]);
    // Same data is not enough: the committed bytes must be exactly what the exporter writes.
    expect(readFileSync(SNAPSHOT, "utf8") === texto).toBe(true);
  });

  it("names every stale, added and removed article", () => {
    const versionado = exportarCorpusDeAyuda(CONTENIDO);
    const [primero, segundo, tercero] = CONTENIDO.articulos;
    const alterado: ContenidoAyuda = {
      modulos: CONTENIDO.modulos,
      articulos: [
        { ...primero, introduccion: `${primero.introduccion} (editado)` },
        // `segundo` removed from the content.
        tercero,
        ...CONTENIDO.articulos.slice(3),
        { ...segundo, slug: "articulo-nuevo" },
      ],
    };

    const diferencias = diferenciasDelCorpus(versionado, exportarCorpusDeAyuda(alterado));

    const claveDe = (a: { moduloSlug: string; slug: string }) => `${a.moduloSlug}/${a.slug}`;
    expect(diferencias).toContain(`Stale article in the snapshot: ${claveDe(primero)}`);
    expect(diferencias).toContain(
      `Article added without regenerating the snapshot: ${segundo.moduloSlug}/articulo-nuevo`,
    );
    expect(diferencias).toContain(
      `Article removed from the content but still in the snapshot: ${claveDe(segundo)}`,
    );
    expect(diferencias).toHaveLength(3);
  });

  it("permission lists travel exactly and an empty list stays empty", () => {
    const corpus = exportarCorpusDeAyuda(CONTENIDO);

    for (const modulo of CONTENIDO.modulos) {
      expect(corpus.modulos.find((m) => m.slug === modulo.slug)?.permisos).toEqual(modulo.permisos);
    }
    for (const articulo of CONTENIDO.articulos) {
      const copia = corpus.articulos.find(
        (a) => a.moduloSlug === articulo.moduloSlug && a.slug === articulo.slug,
      );
      expect(copia?.permisos).toEqual(articulo.permisos);
    }
    // At least one article and one module really are open to every authenticated user.
    expect(corpus.articulos.some((a) => a.permisos.length === 0)).toBe(true);
    expect(corpus.modulos.some((m) => m.permisos.length === 0)).toBe(true);
  });
});
