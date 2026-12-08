"""All settings come from environment variables (or a local .env file), never from code."""

import os
from dataclasses import dataclass

from dotenv import load_dotenv

load_dotenv()


@dataclass(frozen=True)
class Settings:
    llm_api_key: str
    llm_base_url: str
    llm_model: str
    llm_fallback_models: tuple[str, ...]
    llm_timeout_seconds: float
    tools_api_url: str
    tools_auth: bool
    max_tool_rounds: int
    max_history_messages: int


def load_settings() -> Settings:
    fallbacks = os.getenv("LLM_FALLBACK_MODELS", "")
    return Settings(
        llm_api_key=os.getenv("LLM_API_KEY", ""),
        llm_base_url=os.getenv("LLM_BASE_URL", "https://api.groq.com/openai/v1").rstrip("/"),
        llm_model=os.getenv("LLM_MODEL", "openai/gpt-oss-120b"),
        llm_fallback_models=tuple(m.strip() for m in fallbacks.split(",") if m.strip()),
        llm_timeout_seconds=float(os.getenv("LLM_TIMEOUT_SECONDS", "60")),
        tools_api_url=os.getenv("TOOLS_API_URL", "http://localhost:5100").rstrip("/"),
        tools_auth=os.getenv("TOOLS_AUTH", "false").lower() == "true",
        max_tool_rounds=int(os.getenv("MAX_TOOL_ROUNDS", "5")),
        max_history_messages=int(os.getenv("MAX_HISTORY_MESSAGES", "12")),
    )
