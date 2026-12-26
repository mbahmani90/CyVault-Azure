"""Keeps the layers apart: which package may import what."""

import ast
import sys
from pathlib import Path

import pytest

APP = Path(__file__).parent.parent
AGENTS = ("stock", "accounts")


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


def files_of(package: str) -> list[Path]:
    files = list((APP / package).rglob("*.py"))
    assert files
    return files


@pytest.mark.parametrize("agent", AGENTS)
def test_domain_is_plain_python(agent: str) -> None:
    for file in files_of(f"{agent}/domain"):
        for name in imports_of(file):
            is_standard_library = name.split(".")[0] in sys.stdlib_module_names
            assert is_standard_library or name.startswith(f"{agent}.domain"), f"{file} imports {name}"


@pytest.mark.parametrize("agent", AGENTS)
@pytest.mark.parametrize(
    ("layer", "forbidden"), [("data", ("api", "agent")), ("agent", ("api", "data")), ("api", ("",))]
)
def test_layers_only_know_the_domain(agent: str, layer: str, forbidden: tuple[str, ...]) -> None:
    packages = tuple(f"{agent}.{name}" for name in forbidden)
    for file in files_of(f"{agent}/{layer}"):
        assert not [name for name in imports_of(file) if name.startswith(packages)], file


@pytest.mark.parametrize(
    ("package", "others"),
    [("stock", ("accounts",)), ("accounts", ("stock",)), ("shared", ("stock", "accounts"))],
)
def test_the_agents_dont_know_each_other(package: str, others: tuple[str, ...]) -> None:
    for file in files_of(package):
        assert not {name.split(".")[0] for name in imports_of(file)} & set(others), file
