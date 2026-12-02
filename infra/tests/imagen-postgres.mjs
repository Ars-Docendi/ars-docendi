// The PostgreSQL image the infra integration tests run against: the one built from
// infra/postgres/Dockerfile (PostgreSQL 18 on Alpine plus pgvector), not a pulled tag,
// so the scripts are exercised against what the hosts deploy. Docker's layer cache
// makes every build after the first one a no-op.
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
