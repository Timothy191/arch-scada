# Reference runtime image for the billing resilience package.
#
# The container intentionally has no default command that writes state. The
# audit database must be mounted as a writable volume, while the root
# filesystem can stay read-only:
#
#   docker run --read-only --tmpfs /tmp \
#     -v billing-data:/var/lib/billing-resilience billing-resilience:1.0.0
FROM python:3.11-slim

LABEL org.opencontainers.image.title="billing-resilience" \
      org.opencontainers.image.version="1.0.0" \
      org.opencontainers.image.description="Billing failure classifier, immutable audit and skip-and-continue runner"

ENV PYTHONUNBUFFERED=1 \
    PYTHONDONTWRITEBYTECODE=1 \
    BILLING_RESILIENCE_DB=/var/lib/billing-resilience/audit.db

RUN groupadd --system --gid 10001 app \
    && useradd --system --uid 10001 --gid app --no-create-home app \
    && mkdir -p /app /var/lib/billing-resilience \
    && chown app:app /var/lib/billing-resilience

WORKDIR /app
COPY billing_resilience /app/billing_resilience
COPY observability /app/observability

# The image itself is read-only for the runtime user. State lives only on the
# mounted volume. No CMD below mutates workflow state or creates the database.
RUN chmod -R a+rX,a-w /app/billing_resilience /app/observability

USER 10001:10001

HEALTHCHECK --interval=30s --timeout=5s --retries=3 \
    CMD ["python", "-c", "import billing_resilience"]

CMD ["python", "-c", "import billing_resilience; print(billing_resilience.__version__)"]