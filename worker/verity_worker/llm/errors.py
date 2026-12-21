"""What can go wrong with a model call, in words the rest of Verity can act on."""
from __future__ import annotations

from enum import StrEnum


class ErrorKind(StrEnum):
    AUTH = "authentication"  # missing or rejected API key: fix .env
    MODEL_NOT_FOUND = "model_not_found"  # wrong model name in MODEL_CHAIN: fix config
    BAD_REQUEST = "bad_request"  # the provider rejected our request: a bug on our side
    RATE_LIMITED = "rate_limited"  # HTTP 429: free-tier quota used up for now
    UNAVAILABLE = "unavailable"  # HTTP 500/502/503: provider overloaded or down
    TIMEOUT = "timeout"  # HTTP 504 or our own time limit
    NETWORK = "network"  # could not reach the provider at all
    LOCAL_UNAVAILABLE = "local_unavailable"  # Ollama not configured or not running
    INVALID_JSON = "invalid_json"  # reply was not JSON
    SCHEMA_INVALID = "schema_invalid"  # JSON, but missing fields / wrong types / bad values


# Problems with the model's answer, not with reaching the model: worth one corrective retry.
OUTPUT_ERRORS = {ErrorKind.INVALID_JSON, ErrorKind.SCHEMA_INVALID}


class ProviderError(Exception):
    """One failed call. Holds only safe facts: never the prompt, the reply text or a key."""

    def __init__(self, kind: ErrorKind, provider: str, model: str, detail: str = "", status: int | None = None):
        self.kind, self.provider, self.model, self.status = kind, provider, model, status
        self.detail = detail[:200]
        super().__init__(f"{provider}:{model} {kind}" + (f" (HTTP {status})" if status else "") + (f": {self.detail}" if self.detail else ""))


class AllModelsUnavailable(Exception):
    """Every entry in the chain failed. `attempts` says what happened to each one."""

    def __init__(self, attempts: list) -> None:
        self.attempts = attempts
        summary = "; ".join(f"{a.provider}:{a.model}={a.outcome}" for a in attempts) or "no models configured"
        super().__init__(f"no model produced a valid answer ({summary})")


def redact(text: str, *secrets: str | None) -> str:
    """Remove any secret that a provider's error message might echo back."""
    for secret in secrets:
        if secret:
            text = text.replace(secret, "[redacted]")
    return text
