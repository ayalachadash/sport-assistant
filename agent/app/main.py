import logging
from contextlib import asynccontextmanager
from dataclasses import asdict
from typing import Literal

import httpx
from fastapi import Depends, FastAPI, HTTPException, Request
from pydantic import BaseModel, Field, field_validator

from .agent import ShoppingAgent
from .catalog import store_catalog
from .config import load_settings
from .llm import LlmError, OpenAICompatibleClient
from .tools_client import ToolsClient, ToolsUnavailable

logging.basicConfig(level=logging.INFO, format="%(asctime)s %(levelname)s %(name)s: %(message)s")
log = logging.getLogger("agent")


@asynccontextmanager
async def lifespan(app: FastAPI):
    settings = load_settings()
    if not settings.llm_api_key:
        log.warning("LLM_API_KEY is not set: /api/chat will answer 503 until it is.")
    async with httpx.AsyncClient() as http:
        tools = ToolsClient(settings.tools_api_url, http, use_id_token=settings.tools_auth)
        app.state.settings = settings
        app.state.tools = tools
        app.state.agent = ShoppingAgent(OpenAICompatibleClient(settings, http), tools, settings)
        yield


app = FastAPI(title="Sport store assistant", lifespan=lifespan)


class Message(BaseModel):
    role: Literal["user", "assistant"]
    content: str = Field(min_length=1, max_length=4000)


class ChatRequest(BaseModel):
    messages: list[Message] = Field(min_length=1, max_length=50)

    @field_validator("messages")
    @classmethod
    def last_message_is_from_the_customer(cls, messages: list[Message]) -> list[Message]:
        if messages[-1].role != "user":
            raise ValueError("the last message must be from the user")
        return messages


class ChatResponse(BaseModel):
    reply: str
    products: list[dict]
    tool_calls: list[dict]
    grounding: Literal["ok", "repaired", "fallback"]


def get_agent(request: Request) -> ShoppingAgent:
    return request.app.state.agent


def get_tools(request: Request) -> ToolsClient:
    return request.app.state.tools


@app.post("/api/chat", response_model=ChatResponse)
async def chat(body: ChatRequest, request: Request, agent: ShoppingAgent = Depends(get_agent)) -> ChatResponse:
    # The browser keeps the conversation, so any instance can answer (Cloud Run scales without shared state).
    limit = request.app.state.settings.max_history_messages
    history = [m.model_dump() for m in body.messages[-limit:]]
    try:
        result = await agent.chat(history)
    except LlmError as e:
        log.error("LLM failure: %s", e)
        raise HTTPException(503, "העוזר לא זמין כרגע. נסו שוב בעוד דקה.") from e
    except ToolsUnavailable as e:
        log.error("Tools failure: %s", e)
        raise HTTPException(503, "קטלוג המוצרים לא זמין כרגע. נסו שוב בעוד דקה.") from e
    return ChatResponse(
        reply=result.reply,
        products=result.products,
        tool_calls=[asdict(t) for t in result.tool_calls],
        grounding=result.grounding,
    )


@app.get("/api/catalog")
async def catalog(tools: ToolsClient = Depends(get_tools)) -> dict:
    """Everything the store sells, by category. Read straight from the tools API: no LLM, no quota."""
    try:
        return {"categories": await store_catalog(tools)}
    except ToolsUnavailable as e:
        log.error("Tools failure: %s", e)
        raise HTTPException(503, "קטלוג המוצרים לא זמין כרגע. נסו שוב בעוד דקה.") from e


@app.get("/api/health")
async def health(request: Request) -> dict:
    settings = request.app.state.settings
    try:
        tools = len(await request.app.state.tools.definitions())
    except ToolsUnavailable:
        tools = 0
    return {"status": "ok" if tools else "degraded", "tools": tools, "model": settings.llm_model,
            "llm_key_configured": bool(settings.llm_api_key)}
