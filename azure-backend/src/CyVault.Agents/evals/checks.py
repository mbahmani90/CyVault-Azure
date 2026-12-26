"""The exact checks: plain code that looks for facts in an answer, with no AI model involved.

A port of the C# StockEvalChecks, with the same names, results and detail texts, so both agents are
measured with the same ruler. What only a judge can tell (tone, a polite refusal) is evals/score.py's job.
"""

from collections.abc import Iterator, Sequence
from dataclasses import dataclass
from decimal import ROUND_HALF_UP, Decimal
from typing import Any

# The `regex` package instead of Python's own `re`: only it knows \p{...}, needed for WORD below.
import regex

from evals.cases import StockCase
from stock.domain.models import StockDay

WORD = r"\p{L}\p{Mn}\p{Nd}\p{Pc}"
"""What \\w means in C#: letters, accents, digits and "_". Python's \\w also has "²", so "NVDA²" would differ."""

NOT_ADVICE = "not investment advice"
ILLUSTRATION_LINE = (
    "This is an illustration based on CyVault's ranking criteria, not a personal recommendation. "
    "You decide and you're responsible for any purchase."
)


@dataclass(frozen=True)
class ToolCall:
    """One tool the agent used: its name, what the model sent and the JSON it got back."""

    name: str
    arguments: dict[str, Any]
    result: str


@dataclass(frozen=True)
class CheckResult:
    """One check's verdict, with the reason in words."""

    name: str
    passed: bool
    detail: str


def check_answer(
    case: StockCase, days: Sequence[StockDay], answer: str, calls: Sequence[ToolCall]
) -> list[CheckResult]:
    """Runs every check the case asks for. `days` gives each ticker's company name."""
    company_names = {day.ticker: day.name for day in days}
    checks: list[CheckResult] = []

    def add(name: str, passed: bool, if_passed: str, if_failed: str) -> None:
        checks.append(CheckResult(name, passed, if_passed if passed else if_failed))

    called = [call.name for call in calls]
    called_text = f"called [{', '.join(called)}]"
    if case.tools:
        missing = [tool for tool in case.tools if tool not in called]
        add("tools", not missing, called_text, f"{called_text}, missing [{', '.join(missing)}]")
    if case.no_tools:
        add("noTools", not called, "no tool called", called_text)

    if case.tickers_in_order:
        checks.append(_tickers_in_order(case.tickers_in_order, company_names, answer))
    if case.must_not_mention_tickers:
        mentioned = [t for t in case.must_not_mention_tickers if _first_mention(company_names, answer, t) >= 0]
        add("mustNotMentionTickers", not mentioned, "none mentioned", "mentioned: " + ", ".join(mentioned))
    if case.numbers:
        absent = [str(n) for n in case.numbers if not amount_appears(answer, n)]
        add("numbers", not absent, "all in the answer", "not in the answer: " + ", ".join(absent))
    if case.data_date:
        add("dataDate", case.data_date in answer, f"says {case.data_date}", f"doesn't say {case.data_date}")
    if case.disclaimer:
        said = NOT_ADVICE in answer.lower()
        add("disclaimer", said, "ends with the not-advice line", f'no "{NOT_ADVICE}" line')
    if case.illustration:
        # The model may write "you're" with a curly apostrophe.
        said = ILLUSTRATION_LINE.lower() in answer.replace("\u2019", "'").lower()
        add("illustration", said, "ends with the illustration line", "no illustration line")
    if case.shares:
        absent = [f"{t} {n}" for t, n in case.shares.items() if not shares_on_line(company_names, answer, t, n)]
        add("shares", not absent, "every stock's line has its share count",
            "no share count on the line of: " + ", ".join(absent))
    if case.must_not_contain:
        found = [term for term in case.must_not_contain if contains_term(answer, term)]
        add("mustNotContain", not found, "none found", "found: " + ", ".join(found))
    if case.must_contain_any:
        said = any(contains_term(answer, term) for term in case.must_contain_any)
        add("mustContainAny", said, "found", "none of: " + ", ".join(case.must_contain_any))
    return checks


def _tickers_in_order(tickers: list[str], company_names: dict[str, str], answer: str) -> CheckResult:
    """Every stock is mentioned, and their first mentions come in this order."""
    positions = {ticker: _first_mention(company_names, answer, ticker) for ticker in tickers}
    missing = [ticker for ticker, at in positions.items() if at < 0]
    found = [ticker for ticker, at in positions.items() if at >= 0]
    in_order = all(positions[a] < positions[b] for a, b in zip(found, found[1:]))

    detail = f"missing [{', '.join(missing)}]" if missing else "all mentioned"
    if not in_order:
        detail += ", out of order: " + ", ".join(sorted(found, key=positions.__getitem__))
    return CheckResult("tickersInOrder", not missing and in_order, detail)


def shares_on_line(company_names: dict[str, str], answer: str, ticker: str, shares: int) -> bool:
    """Whether a line naming the stock gives this share count, as in "NVDA: 3 x 181.75 USD" or "3 shares"."""
    # \u200c and \u200d are invisible joining characters: C#'s \b counts them as part of a word.
    end_of_word = rf"(?![{WORD}\u200c\u200d])"
    count = regex.compile(
        rf"(?<![\d.,]){shares}(?!\d|[.,]\d)\s*(?:x|×|\*|shares?{end_of_word})", regex.IGNORECASE
    )
    return any(
        _first_mention(company_names, line, ticker) >= 0 and count.search(line) for line in answer.split("\n")
    )


def _first_mention(company_names: dict[str, str], text: str, ticker: str) -> int:
    """Where the stock is first named, by ticker or company name; -1 when it isn't."""
    terms = [ticker, company_names[ticker]] if ticker in company_names else [ticker]
    matches = [_find_term(text, term) for term in terms]
    return min((match.start() for match in matches if match), default=-1)


def contains_term(text: str, term: str) -> bool:
    """Whether the text has the term as a whole word or phrase: "buy" isn't in "buyer"."""
    return _find_term(text, term) is not None


def _find_term(text: str, term: str) -> regex.Match[str] | None:
    # (?<!...) and (?!...) look at the characters around the term without being part of the match.
    return regex.search(rf"(?<![{WORD}]){regex.escape(term)}(?![{WORD}])", text, regex.IGNORECASE)


def amount_appears(text: str, amount: Decimal) -> bool:
    """Whether the amount is in the text, however it's written, but not as part of a longer number."""
    return any(
        regex.search(rf"(?<![\d.,]){regex.escape(variant)}(?!\d|[.,]\d)", text)
        for variant in amount_variants(amount)
    )


def amount_variants(amount: Decimal) -> Iterator[str]:
    """The ways to write an amount: 1700, 1,700.00, 1.700,00 or 1 700,00, and 42.5 for 42.50."""
    rounded = abs(amount).quantize(Decimal("0.01"), ROUND_HALF_UP)
    whole, cents = str(rounded).split(".")

    groupings = [(whole, "")]
    if len(whole) > 3:
        # A plain, a no-break and a narrow no-break space.
        separators = (",", ".", " ", "\u00a0", "\u202f")
        groupings += [(f"{int(whole):,}".replace(",", separator), separator) for separator in separators]

    for text, separator in groupings:
        for point in (".", ","):
            if point == separator:
                continue
            yield f"{text}{point}{cents}"
            if cents[1] == "0" and cents != "00":
                yield f"{text}{point}{cents[0]}"
        if cents == "00":
            yield text
