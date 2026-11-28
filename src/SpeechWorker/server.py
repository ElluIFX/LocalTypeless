from rich.console import Console

from core import get_logger

logger = get_logger("speech_worker")
console = Console(stderr=True, highlight=False)
