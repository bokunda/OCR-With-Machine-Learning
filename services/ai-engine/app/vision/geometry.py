def clamp01(value: float) -> float:
    """Clamp a normalized coordinate or score to the [0, 1] range."""
    return max(0.0, min(1.0, float(value)))
