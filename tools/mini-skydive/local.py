"""用 MiniSkydive-Windows v0.2.0 的 .venv 执行 local.py check 或 local.py desktop。"""
import asyncio
import json
import os
from pathlib import Path
import re
import secrets
import socket
import sys
import tempfile
import threading
import time
import tomllib

APP = Path(sys.prefix).parent
CONFIG = Path(__file__).with_suffix(".toml")


def profile(temp):
    if not (APP / "windows/miniskydive_win.py").is_file():
        raise RuntimeError("请使用 MiniSkydive-Windows 下 .venv 中的 python.exe。")
    sys.path[:0] = [str(APP / "src"), str(APP / "windows")]
    # 仅清理当前启动器进程，隔离系统代理、远程凭据及原生浮条的已保存设置。
    for name in list(os.environ):
        if name.upper().startswith(("SKYDIVE_", "MINISKYDIVE_", "OPENAI_", "GEMINI_")) or name.upper().endswith("_PROXY"):
            del os.environ[name]
    os.environ.update(LOCALAPPDATA=temp, NO_PROXY="*")
    from skydive_agent.config import AppConfig

    cfg = AppConfig()  # 忽略用户的在线配置、环境变量和 .env.local。
    llm = tomllib.loads(CONFIG.read_text(encoding="utf-8-sig"))["llm"]
    cfg.llm.base_url = llm["base_url"]
    port = re.fullmatch(r"http://127\.0\.0\.1:([1-9][0-9]{0,4})/v1", cfg.llm.base_url)
    if not port or int(port[1]) > 65535 or llm["dialect"] not in ("openai", "deepseek", "qwen4"):
        raise ValueError("请在 local.toml 中设置本机 Basalt 的 HTTP 地址和协议。")
    cfg.llm.model, cfg.llm.dialect = llm["model"].strip(), llm["dialect"]
    cfg.llm.api_key_cleared = cfg.asr.api_key_cleared = True
    cfg.llm.fallback_base_url = cfg.llm.fallback_api_key_value = ""
    cfg.llm.timeout_s, cfg.llm.action_max_tokens, cfg.llm.reflect_max_tokens = 120, 512, 1536
    cfg.context.max_tokens, cfg.context.reserve_output_tokens = 32768, 2048
    cfg.context.runs_dir = temp
    cfg.context.restore_recent_memory = cfg.context.persistent_desktop_memory = cfg.context.prefill_on_rollover = False
    cfg.agent.device_target, cfg.agent.dry_run = "windows", True
    cfg.agent.auto_capture_screen = cfg.agent.proactive_screen_watch = False
    cfg.agent.early_action_on_partial = cfg.agent.allow_slow_bash = False
    cfg.agent.max_steps_per_task, cfg.agent.fast_burst_max_steps = 8, 4
    cfg.agent.watch_max_edge, cfg.agent.jpeg_quality = 1280, 70

    voice, vad = APP / "models/sensevoice", APP / "models/silero_vad.onnx"
    for path in (voice / "model.int8.onnx", voice / "tokens.txt", vad):
        if not path.is_file() or not path.stat().st_size:
            raise FileNotFoundError(f"便携包缺少语音文件 {path}")
    cfg.asr.mode, cfg.asr.endpoint, cfg.asr.local_model_dir = "local", "", str(voice)
    cfg.vad.silero_model_path, cfg.vad.streaming_partial = str(vad), False
    return cfg


def session_type():
    from skydive_agent.api.skydive_session import SkydiveAppSession

    class LocalSession(SkydiveAppSession):
        async def handle_json(self, raw_text):
            # v0.2.0 原生浮条默认请求实操，每次连接均以本次控制台授权为准。
            msg = json.loads(raw_text)
            if msg.get("type") == "session.create" and self.base_runtime.cfg.agent.dry_run:
                msg["data"].update(mode="dry-run", drive_consent=False)
                await super().handle_json(json.dumps(msg))
                self.drive_consent = False
            else:
                await super().handle_json(raw_text)

    return LocalSession


async def check(cfg):
    from skydive_agent.actions.executor import DryRunExecutor
    from skydive_agent.agent.runtime import SkyDiveRuntime

    class Offline(session_type()):
        async def emit(self, *args, **kwargs):
            pass

    runtime = SkyDiveRuntime(cfg)
    try:
        async with asyncio.timeout(60):
            await runtime.asr.transcribe(bytes(32000), 16000)
        session = Offline(None, runtime)
        await session.handle_json('{"type":"session.create","data":{"mode":"drive","drive_consent":true}}')
        if session.mode != "dry-run" or session.drive_consent or not isinstance(runtime.executor, DryRunExecutor):
            raise RuntimeError("预览模式未生效。")
        await session.runtime.aclose()
        print("离线检查通过。已验证静音识别和预览模式，未启动浮条、采集设备或连接 Basalt。")
    finally:
        await runtime.aclose()


def desktop(cfg):
    import httpx
    from skydive_agent.llm.realtime_bridge import resolve_realtime_provider

    models = httpx.get(cfg.llm.base_url + "/models", timeout=8, trust_env=False)
    aliases = [row["id"] for row in models.raise_for_status().json()["data"]]
    if not cfg.llm.model and len(aliases) == 1:
        cfg.llm.model = aliases[0]
        if cfg.llm.model.lower() == "qwen4":
            cfg.llm.dialect = "qwen4"
    if cfg.llm.model not in aliases or resolve_realtime_provider(cfg.llm):
        raise ValueError("请在 ABox 中重新选择支持图片输入的本地模型。")

    print(f"MiniSkydive · {cfg.llm.model} · {cfg.llm.base_url}")
    print("两种模式都会持续采集主屏幕和麦克风，交由本机处理。请先关闭敏感窗口。")
    print("Stop 中止当前任务，Mic OFF 暂停语音，× 退出并清理临时记录。")
    print("V 仅预览。DRIVE 还允许真实点击、输入和打开应用或网页，可能误操作。")
    choice = input("输入 V 或 DRIVE 并回车授权，直接回车取消。").strip().upper()
    if choice not in ("V", "DRIVE"):
        return
    cfg.agent.dry_run = choice == "V"
    run_client(cfg)


def run_client(cfg):
    import uvicorn
    from miniskydive_win import MiniSkydiveWindowsClient
    from skydive_agent.actions.executor import DryRunExecutor
    from skydive_agent.agent.runtime import SkyDiveRuntime
    from starlette.applications import Starlette
    from starlette.routing import WebSocketRoute

    session = session_type()

    async def connect(ws):
        runtime = SkyDiveRuntime(cfg)
        try:
            await session(ws, runtime).run()
        finally:
            await runtime.aclose()

    # 单次随机 WebSocket 地址，不提供通用控制、截屏或配置接口。
    route = "/v1/session/" + secrets.token_urlsafe(32)
    app = Starlette(routes=[WebSocketRoute(route, connect)])
    with socket.socket() as listener:
        listener.bind(("127.0.0.1", 0))
        port = listener.getsockname()[1]
        server = uvicorn.Server(uvicorn.Config(app, access_log=False, log_level="error", ws="websockets-sansio"))
        thread = threading.Thread(target=server.run, kwargs={"sockets": [listener]}, daemon=True)
        thread.start()
        try:
            deadline = time.monotonic() + 15
            while not server.started:
                if not thread.is_alive() or time.monotonic() >= deadline:
                    raise RuntimeError("MiniSkydive 会话启动失败。")
                time.sleep(0.1)
            bar = MiniSkydiveWindowsClient(f"ws://127.0.0.1:{port}{route}", max_edge=cfg.agent.watch_max_edge)
            bar._hydrate_saved_settings_to_backend = bar._sync_runtime_config_from_backend = lambda: None
            bar.settings_btn.configure(text="预览" if cfg.agent.dry_run else "实操", state="disabled")
            bar.jpeg_quality = cfg.agent.jpeg_quality
            if cfg.agent.dry_run:
                bar.executor = DryRunExecutor()
            bar.run()
        finally:
            server.should_exit = True
            thread.join(8)


if __name__ == "__main__":
    if sys.argv[1:] not in (["check"], ["desktop"]):
        sys.exit("用法：local.py check 或 local.py desktop")
    try:
        with tempfile.TemporaryDirectory(prefix="abox-mini-") as temp:
            cfg = profile(temp)
            if sys.argv[1] == "check":
                asyncio.run(check(cfg))
            else:
                desktop(cfg)
    except Exception as exc:
        print(f"MiniSkydive 启动失败。{exc}", file=sys.stderr)
        if sys.argv[1] == "desktop" and sys.stdin.isatty():
            input("按回车退出。")
        sys.exit(1)
