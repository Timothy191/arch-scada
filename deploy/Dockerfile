# Reference runtime image for the billing resilience package.
#
# Phase 5 remediation: multi-stage, digest-pinned Alpine runtime. Build
# tooling (pip, setuptools, wheel, jaraco-context) is deliberately removed
# from the runtime stage. The application is copied from a wheel, not from
# the build environment.
#
#   docker run --read-only --tmpfs /tmp \
#     -v billing-data:/var/lib/billing-resilience billing-resilience:phase5-remediated
ARG PYTHON_IMAGE=python:3.11.18-alpine3.24@sha256:7fbad8e4652eae0186429a6f26cf5b23e27e8c6fd7ac4d0cfd7a6988cdeea1e1

FROM ${PYTHON_IMAGE} AS build

WORKDIR /build
COPY pyproject.toml /build/pyproject.toml
COPY billing_resilience /build/billing_resilience
COPY observability /build/observability

RUN python -m pip wheel --no-build-isolation --no-deps --wheel-dir /build/dist /build

FROM ${PYTHON_IMAGE} AS runtime

LABEL org.opencontainers.image.title="billing-resilience" \
      org.opencontainers.image.version="1.0.0" \
      org.opencontainers.image.description="Billing failure classifier, immutable audit and skip-and-continue runner"

ENV PYTHONUNBUFFERED=1 \
    PYTHONDONTWRITEBYTECODE=1 \
    PYTHONPATH=/app \
    BILLING_RESILIENCE_DB=/var/lib/billing-resilience/audit.db

# Remove all build/install tooling and its vendored dependencies from the
# runtime layer. This is the fix-by-construction path for wheel and
# jaraco-context; neither package is needed by the module at runtime.
RUN rm -rf \
      /usr/local/lib/python3.11/site-packages/pip* \
      /usr/local/lib/python3.11/site-packages/wheel* \
      /usr/local/lib/python3.11/site-packages/setuptools* \
      /usr/local/lib/python3.11/site-packages/pkg_resources* \
      /usr/local/lib/python3.11/site-packages/_distutils_hack* \
      /usr/local/lib/python3.11/site-packages/distutils-precedence.pth \
      /usr/local/lib/python3.11/site-packages/jaraco* \
      /usr/local/lib/python3.11/ensurepip \
      /usr/local/bin/pip* /usr/local/bin/wheel* \
    && addgroup -S -g 10001 app \
    && adduser -S -D -H -u 10001 -G app app \
    && mkdir -p /app /var/lib/billing-resilience \
    && chown app:app /var/lib/billing-resilience

WORKDIR /app
COPY --from=build /build/dist/*.whl /tmp/billing_resilience.whl
RUN python -m zipfile -e /tmp/billing_resilience.whl /app \
    && rm /tmp/billing_resilience.whl \
    && chmod -R a+rX,a-w /app

USER 10001:10001

HEALTHCHECK --interval=30s --timeout=5s --retries=3 \
    CMD ["python", "-c", "import billing_resilience"]

CMD ["python", "-c", "import billing_resilience; print(billing_resilience.__version__)"]
