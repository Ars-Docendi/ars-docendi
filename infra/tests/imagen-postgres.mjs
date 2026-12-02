import { spawnSync } from "node:child_process";
import { join } from "node:path";

export const imagenPostgres = "arsdocendi-postgres:test";

export function construirImagenPostgres(repo) {
  const r = spawnSync("docker", ["build", "-t", imagenPostgres, join(repo, "infra/postgres")], {
    encoding: "utf8",
    timeout: 600000,
  });
  if (r.status !== 0) throw new Error(`docker build ${imagenPostgres}: ${r.stderr}`);
  return imagenPostgres;
}
