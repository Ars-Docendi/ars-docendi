# PostgreSQL 18 on Alpine plus pgvector, compiled from source.
#
# Not published and not run on the hosts: they keep stock postgres:18-alpine. The
# deploy (asegurar_pgvector in infra/scripts/_comun.sh) builds this image only to copy
# vector.so and the extension files into the running server. Dev compose, the backend
# test fixture and the eval script run it directly. Same base family as the hosts
# (musl, same PostgreSQL major), so the binaries load there. See design D5 of the
# asistente-centro-de-ayuda change and infra/README.md section 2a.
#
# The base is pinned by the digest of the multi-arch index published for
# postgres:18-alpine (resolved with `docker buildx imagetools inspect`). To move
# to a newer PostgreSQL 18 patch release, resolve a new digest and rebuild;
# the tag alone is deliberately not trusted.
FROM postgres:18-alpine@sha256:0115267ab5a509022df9319c77be365cef335adb71556c75f60f5360ee247e71

ARG PGVECTOR_VERSION=v0.8.7
# Commit that the pgvector tag must resolve to. A moved or replaced tag fails the build.
ARG PGVECTOR_COMMIT=f37c13f68b57d2c3472b2214fbcff699d6d34876

# OPTFLAGS="" drops -march=native, so an image built on a CI runner runs on any
# x86-64 host. with_llvm=no skips the JIT bitcode: an exact scan over a few
# hundred rows never reaches the JIT cost thresholds.
RUN set -eux; \
    apk add --no-cache --virtual .build-deps build-base git; \
    git clone --branch "${PGVECTOR_VERSION}" --depth 1 https://github.com/pgvector/pgvector.git /tmp/pgvector; \
    cd /tmp/pgvector; \
    test "$(git rev-parse HEAD)" = "${PGVECTOR_COMMIT}"; \
    make OPTFLAGS="" with_llvm=no; \
    make install with_llvm=no; \
    cd /; \
    rm -rf /tmp/pgvector; \
    apk del .build-deps
