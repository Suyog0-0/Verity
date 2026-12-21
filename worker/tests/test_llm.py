"""Model module tests. No network: fake providers, a fake Gemini SDK client and httpx.MockTransport."""
from __future__ import annotations

import asyncio
import logging
from types import SimpleNamespace
from typing import Literal

import httpx
import httpx2
import pytest
from google.genai import errors as genai_errors
from pydantic import BaseModel

from verity_worker.llm import (AllModelsUnavailable, ErrorKind, GeminiProvider, ModelService, OllamaProvider,
                               ProviderError, RawReply, parse_chain)

CHAIN = parse_chain("gemini-helium,gemini-3.8-flash,ollama:mimo-v2.6:9b")
FAKE_KEY = "AIzaFAKE-test-key-0000000000000000000"
PROMPT = "Synthetic test: return ok=true, answer=5, level=low. SECRET-PROMPT-MARKER"
GOOD = '{"ok": true, "answer": 5, "level": "low"}'


class Verdict(BaseModel):
    ok: bool
    answer: int
    level: Literal["low", "high"]


def run(coro):
    return asyncio.run(coro)


def err(kind: ErrorKind, status: int | None = None) -> ProviderError:
    return ProviderError(kind, "?", "?", status=status)


class FakeProvider:
    """Plays a script per model: each step is reply text or a ProviderError to raise."""

    def __init__(self, name: str, script: dict[str, list]):
        self.name, self.script, self.calls = name, {m: list(s) for m, s in script.items()}, []

    async def generate(self, model, prompt, schema):
        self.calls.append((model, prompt))
        step = self.script[model].pop(0)
        if isinstance(step, ProviderError):
            raise ProviderError(step.kind, self.name, model, step.detail, step.status)
        return RawReply(step, f"{model}-001", 11, 7)


def service(gemini: dict | None = None, ollama: dict | None = None):
    g, o = FakeProvider("gemini", gemini or {}), FakeProvider("ollama", ollama or {})
    return ModelService(CHAIN, {"gemini": g, "ollama": o}), g, o


def outcomes(result_or_exc):
    return [(a.model, a.outcome) for a in result_or_exc.attempts]


# 1, 14
def test_primary_success_and_metadata():
    svc, g, o = service({"gemini-helium": [GOOD]})
    result = run(svc.generate(PROMPT, Verdict))
    assert result.data == Verdict(ok=True, answer=5, level="low")
    assert (result.provider, result.requested_model, result.model) == ("gemini", "gemini-helium", "gemini-helium-001")
    assert result.calls == 1 and not result.fallback_used
    assert (result.input_tokens, result.output_tokens) == (11, 7)
    assert o.calls == []


# 2, 5
def test_primary_overloaded_secondary_answers():
    svc, g, _ = service({"gemini-helium": [err(ErrorKind.UNAVAILABLE, 503)], "gemini-3.8-flash": [GOOD]})
    result = run(svc.generate(PROMPT, Verdict))
    assert result.requested_model == "gemini-3.8-flash" and result.fallback_used
    assert outcomes(result) == [("gemini-helium", "unavailable"), ("gemini-3.8-flash", "ok")]
    assert [m for m, _ in g.calls].count("gemini-helium") == 1  # an overloaded model is not retried


# 3
def test_both_gemini_fail_ollama_answers():
    svc, _, o = service({"gemini-helium": [err(ErrorKind.UNAVAILABLE, 503)],
                         "gemini-3.8-flash": [err(ErrorKind.TIMEOUT, 504)]}, {"mimo-v2.6:9b": [GOOD]})
    result = run(svc.generate(PROMPT, Verdict))
    assert (result.provider, result.requested_model) == ("ollama", "mimo-v2.6:9b")
    assert outcomes(result) == [("gemini-helium", "unavailable"), ("gemini-3.8-flash", "timeout"), ("mimo-v2.6:9b", "ok")]


# 4
def test_rate_limit_moves_on_without_retry():
    svc, g, _ = service({"gemini-helium": [err(ErrorKind.RATE_LIMITED, 429)], "gemini-3.8-flash": [GOOD]})
    result = run(svc.generate(PROMPT, Verdict))
    assert result.attempts[0].outcome == "rate_limited" and result.attempts[0].status == 429
    assert len(g.calls) == 2


# 8, 10
def test_malformed_json_gets_one_corrective_call():
    svc, g, _ = service({"gemini-helium": ["Sure! here you go: {ok: yes}", GOOD]})
    result = run(svc.generate(PROMPT, Verdict))
    assert outcomes(result) == [("gemini-helium", "invalid_json"), ("gemini-helium", "ok")]
    assert result.attempts[1].corrective and not result.fallback_used
    assert "previous reply was rejected" in g.calls[1][1]


# 9, 10
@pytest.mark.parametrize("bad", [
    '{"ok": true, "level": "low"}',                     # missing field
    '{"ok": true, "answer": "five", "level": "low"}',   # wrong type
    '{"ok": true, "answer": 5, "level": "medium"}',     # not an allowed value
])
def test_schema_failures_then_fallback(bad):
    svc, g, _ = service({"gemini-helium": [bad, bad], "gemini-3.8-flash": [GOOD]})
    result = run(svc.generate(PROMPT, Verdict))
    assert outcomes(result) == [("gemini-helium", "schema_invalid"), ("gemini-helium", "schema_invalid"),
                                ("gemini-3.8-flash", "ok")]
    assert [m for m, _ in g.calls].count("gemini-helium") == 2  # one corrective call, never more


def test_schema_error_detail_never_contains_the_reply():
    svc, _, _ = service({"gemini-helium": ['{"ok": true, "answer": "PRIVATE-VALUE", "level": "low"}'] * 2,
                         "gemini-3.8-flash": [err(ErrorKind.UNAVAILABLE, 503)]},
                        {"mimo-v2.6:9b": [err(ErrorKind.LOCAL_UNAVAILABLE)]})
    with pytest.raises(AllModelsUnavailable) as info:
        run(svc.generate(PROMPT, Verdict))
    assert "PRIVATE-VALUE" not in str(info.value)


# 11, 16
def test_all_unavailable_is_a_typed_error_and_bounded():
    always_bad = ["not json"] * 10
    svc, g, o = service({"gemini-helium": list(always_bad), "gemini-3.8-flash": list(always_bad)},
                        {"mimo-v2.6:9b": list(always_bad)})
    with pytest.raises(AllModelsUnavailable) as info:
        run(svc.generate(PROMPT, Verdict))
    assert len(g.calls) + len(o.calls) == 2 * len(CHAIN)  # hard upper bound: 2 calls per entry
    assert len(info.value.attempts) == 6


# 13
def test_rejected_key_skips_the_other_gemini_model():
    svc, g, o = service({"gemini-helium": [err(ErrorKind.AUTH, 400)], "gemini-3.8-flash": [GOOD]},
                        {"mimo-v2.6:9b": [GOOD]})
    result = run(svc.generate(PROMPT, Verdict))
    assert outcomes(result) == [("gemini-helium", "authentication"), ("gemini-3.8-flash", "skipped"),
                                ("mimo-v2.6:9b", "ok")]
    assert [m for m, _ in g.calls] == ["gemini-helium"]


def test_our_own_bugs_are_not_hidden_by_fallback():
    class Broken:
        name = "gemini"

        async def generate(self, model, prompt, schema):
            raise TypeError("bug in our code")

    svc = ModelService(CHAIN, {"gemini": Broken(), "ollama": FakeProvider("ollama", {"mimo-v2.6:9b": [GOOD]})})
    with pytest.raises(TypeError):
        run(svc.generate(PROMPT, Verdict))


# ---------- Gemini adapter: real class, fake SDK client ----------
class FakeGeminiClient:
    def __init__(self, outcome):
        async def generate_content(**kwargs):
            self.kwargs = kwargs
            if isinstance(outcome, Exception):
                raise outcome
            return outcome
        self.aio = SimpleNamespace(models=SimpleNamespace(generate_content=generate_content))


def gemini_with(outcome, key=FAKE_KEY):
    return GeminiProvider(key, client=FakeGeminiClient(outcome))


def api_error(cls, code, status, message):
    return cls(code, {"error": {"code": code, "status": status, "message": message}})


@pytest.mark.parametrize("exc, kind", [
    (api_error(genai_errors.ClientError, 429, "RESOURCE_EXHAUSTED", "quota"), ErrorKind.RATE_LIMITED),
    (api_error(genai_errors.ServerError, 503, "UNAVAILABLE", "high demand"), ErrorKind.UNAVAILABLE),
    (api_error(genai_errors.ServerError, 504, "DEADLINE_EXCEEDED", "slow"), ErrorKind.TIMEOUT),
    (api_error(genai_errors.ClientError, 404, "NOT_FOUND", "models/x is not found"), ErrorKind.MODEL_NOT_FOUND),
    (api_error(genai_errors.ClientError, 403, "PERMISSION_DENIED", "denied"), ErrorKind.AUTH),
    (api_error(genai_errors.ClientError, 400, "INVALID_ARGUMENT", f"API key not valid: {FAKE_KEY}"), ErrorKind.AUTH),
    (api_error(genai_errors.ClientError, 400, "INVALID_ARGUMENT", "bad schema"), ErrorKind.BAD_REQUEST),
    (httpx.ReadTimeout("slow"), ErrorKind.TIMEOUT),
    (httpx.ConnectError("offline"), ErrorKind.NETWORK),
    (httpx2.ReadTimeout("slow"), ErrorKind.TIMEOUT),  # what google-genai actually raises
    (httpx2.ConnectError("offline"), ErrorKind.NETWORK),
])
def test_gemini_errors_are_classified_and_redacted(exc, kind):
    with pytest.raises(ProviderError) as info:
        run(gemini_with(exc).generate("gemini-helium", PROMPT, Verdict.model_json_schema()))
    assert info.value.kind is kind
    assert FAKE_KEY not in str(info.value)


def test_gemini_missing_key_fails_before_any_request():
    provider = gemini_with(AssertionError("must not be called"), key=None)
    with pytest.raises(ProviderError) as info:
        run(provider.generate("gemini-helium", PROMPT, {}))
    assert info.value.kind is ErrorKind.AUTH


def test_gemini_success_sends_schema_and_reports_version():
    reply = SimpleNamespace(text=GOOD, model_version="gemini-helium-002", candidates=[],
                            usage_metadata=SimpleNamespace(prompt_token_count=9, candidates_token_count=4))
    provider = gemini_with(reply)
    raw = run(provider.generate("gemini-helium", PROMPT, Verdict.model_json_schema()))
    assert raw == RawReply(GOOD, "gemini-helium-002", 9, 4)
    config = provider._client.kwargs["config"]
    assert config.response_mime_type == "application/json" and config.response_json_schema["required"]


def test_gemini_empty_reply_is_invalid_output():
    reply = SimpleNamespace(text=None, model_version="x", usage_metadata=None,
                            candidates=[SimpleNamespace(finish_reason="MAX_TOKENS")])
    with pytest.raises(ProviderError) as info:
        run(gemini_with(reply).generate("gemini-helium", PROMPT, {}))
    assert info.value.kind is ErrorKind.INVALID_JSON


# ---------- Ollama adapter: real class, mock HTTP ----------
def ollama_with(handler, base_url="http://ollama.test"):
    return OllamaProvider(base_url, transport=httpx.MockTransport(handler))


def test_ollama_success_unloads_model_and_reports_tokens():
    seen = {}

    def handler(request):
        import json
        seen.update(json.loads(request.content))
        return httpx.Response(200, json={"model": "mimo-v2.6:9b", "message": {"content": GOOD},
                                         "prompt_eval_count": 20, "eval_count": 8})
    raw = run(ollama_with(handler).generate("mimo-v2.6:9b", PROMPT, Verdict.model_json_schema()))
    assert raw == RawReply(GOOD, "mimo-v2.6:9b", 20, 8)
    assert seen["keep_alive"] == 0 and seen["format"]["required"] and seen["stream"] is False


# 12
@pytest.mark.parametrize("handler, kind", [
    (lambda r: (_ for _ in ()).throw(httpx.ConnectError("refused")), ErrorKind.LOCAL_UNAVAILABLE),
    (lambda r: (_ for _ in ()).throw(httpx.ReadTimeout("slow")), ErrorKind.TIMEOUT),
    (lambda r: httpx.Response(404, json={"error": "model 'x' not found"}), ErrorKind.MODEL_NOT_FOUND),
    (lambda r: httpx.Response(500, json={"error": "boom"}), ErrorKind.UNAVAILABLE),
])
def test_ollama_errors_are_classified(handler, kind):
    with pytest.raises(ProviderError) as info:
        run(ollama_with(handler).generate("mimo-v2.6:9b", PROMPT, {}))
    assert info.value.kind is kind


def test_ollama_not_configured_means_local_unavailable():
    with pytest.raises(ProviderError) as info:
        run(OllamaProvider(None).generate("mimo-v2.6:9b", PROMPT, {}))
    assert info.value.kind is ErrorKind.LOCAL_UNAVAILABLE


def test_cloud_without_ollama_ends_in_a_clear_error():
    """Like a cloud worker: Gemini overloaded, no OLLAMA_BASE_URL."""
    gemini = FakeProvider("gemini", {"gemini-helium": [err(ErrorKind.UNAVAILABLE, 503)],
                                     "gemini-3.8-flash": [err(ErrorKind.UNAVAILABLE, 503)]})
    svc = ModelService(CHAIN, {"gemini": gemini, "ollama": OllamaProvider(None)})
    with pytest.raises(AllModelsUnavailable) as info:
        run(svc.generate(PROMPT, Verdict))
    assert outcomes(info.value)[-1] == ("mimo-v2.6:9b", "local_unavailable")


# ---------- configuration ----------
def test_chain_comes_from_config():
    assert CHAIN == [("gemini", "gemini-helium"), ("gemini", "gemini-3.8-flash"), ("ollama", "mimo-v2.6:9b")]
    for bad in ("", " , ", "ollama:"):
        with pytest.raises(ValueError):
            parse_chain(bad)
    with pytest.raises(ValueError):
        ModelService.from_env({"GEMINI_API_KEY": "x"})  # no MODEL_CHAIN: no hidden default
    with pytest.raises(ValueError):
        ModelService(CHAIN, {"gemini": FakeProvider("gemini", {})})  # no adapter for ollama


def test_from_env_builds_both_adapters():
    svc = ModelService.from_env({"MODEL_CHAIN": "gemini-helium,ollama:mimo-v2.6:9b", "GEMINI_API_KEY": FAKE_KEY,
                                 "OLLAMA_BASE_URL": "http://localhost:11434"})
    assert svc.chain == [("gemini", "gemini-helium"), ("ollama", "mimo-v2.6:9b")]
    assert isinstance(svc.providers["gemini"], GeminiProvider) and isinstance(svc.providers["ollama"], OllamaProvider)


# 15
def test_logs_hold_no_secrets_or_prompts(caplog):
    caplog.set_level(logging.DEBUG, logger="verity.llm")
    leaky = api_error(genai_errors.ClientError, 400, "INVALID_ARGUMENT", f"API key not valid: {FAKE_KEY}")
    svc = ModelService(CHAIN, {"gemini": gemini_with(leaky),
                               "ollama": FakeProvider("ollama", {"mimo-v2.6:9b": ["nope", GOOD]})})
    result = run(svc.generate(PROMPT, Verdict))
    assert result.provider == "ollama"
    text = caplog.text + repr(result)
    assert FAKE_KEY not in text and "SECRET-PROMPT-MARKER" not in text
