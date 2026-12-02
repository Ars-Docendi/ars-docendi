import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import { test } from "node:test";

const compose = readFileSync(new URL("../compose/compose.embeddings.yml", import.meta.url), "utf8");
// Comments explain the file and mention the forbidden keys: assert on code only.
const codigo = compose
  .split("\n")
  .filter((linea) => !linea.trimStart().startsWith("#"))
  .join("\n");

test("the embeddings runtime is CPU only", () => {
  assert.doesNotMatch(codigo, /^\s*(gpus|devices|runtime)\s*:/m);
  assert.doesNotMatch(codigo, /capabilities\s*:/);
  assert.match(codigo, /CUDA_VISIBLE_DEVICES: ""/);
});

test("the image is pinned by digest and the model by revision", () => {
  assert.match(codigo, /image: \S+text-embeddings-inference@sha256:[0-9a-f]{64}\b/);
  assert.match(codigo, /--revision=[0-9a-f]{40}\b/);
});

test("bge-m3 keeps its memory bounded", () => {
  // Without the flag the model needs about 10 GiB (design D2).
  assert.match(codigo, /--max-batch-tokens=2048\b/);
  assert.match(codigo, /mem_limit: 4g/);
});

test("the runtime publishes no port", () => {
  assert.doesNotMatch(codigo, /^\s*(ports|expose)\s*:/m);
});
