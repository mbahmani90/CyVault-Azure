"""Keeps the layers apart: which package may import what."""

import ast
import sys
from pathlib import Path

import pytest

STOCK = Path(__file__).parent.parent / "stock"


def imports_of(file: Path) -> set[str]:
    """Every module the file imports, by its full name."""
    names: set[str] = set()
    for node in ast.walk(ast.parse(file.read_text(encoding="utf-8"))):
        if isinstance(node, ast.Import):
            names.update(alias.name for alias in node.names)
        elif isinstance(node, ast.ImportFrom):
            assert node.level == 0 and node.module, f"{file.name}: use full imports (from stock.x import y)"
            names.add(node.module)
            names.update(f"{node.module}.{alias.name}" for alias in node.names)
    return names


@pytest.mark.parametrize("file", list((STOCK / "domain").glob("*.py")), ids=lambda file: file.name)
def test_domain_is_plain_python(file: Path) -> None:
    for name in imports_of(file):
        is_standard_library = name.split(".")[0] in sys.stdlib_module_names
        assert is_standard_library or name.startswith("stock.domain"), f"{file.name} imports {name}"


@pytest.mark.parametrize(
    ("layer", "forbidden"),
    [("data", ("stock.api", "stock.agent")), ("agent", ("stock.api", "stock.data")), ("api", ("stock.",))],
)
def test_layers_only_know_the_domain(layer: str, forbidden: tuple[str, ...]) -> None:
    files = list((STOCK / layer).glob("*.py"))
    assert files
    for file in files:
        assert not [name for name in imports_of(file) if name.startswith(forbidden)], file.name
