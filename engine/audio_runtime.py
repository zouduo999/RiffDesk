"""Locations supplied by the host installation, independent of project data."""
import os
from pathlib import Path

MODELS = Path(os.environ.get("RIFFDESK_MODELS") or Path(__file__).resolve().parent / "扒谱组件")
