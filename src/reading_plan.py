"""Sentence, clause and paragraph boundaries for guarded bilingual narration."""
import re
from bisect import bisect_left


_HAN = re.compile(r"[\u3400-\u4dbf\u4e00-\u9fff\uf900-\ufaff\U00020000-\U0002fa1f]")
_LATIN = re.compile(r"[A-Za-z\u00c0-\u024f]")
_WORD = re.compile(r"[^\W_]+(?:['’./-][^\W_]+)*", re.UNICODE)
_LIST = re.compile(r"^(?:[•●▪◦‣*-]\s+|\d{1,4}[.)]\s+)")
_HEADING = re.compile(r"^#{1,6}\s+")
_ENDING = re.compile(r"""(?P<mark>[.?!。！？…]+)(?P<closers>["'”’»）)\]】」』]*)""")
_TITLE = {"dr", "mr", "mrs", "ms", "prof", "gen", "sen", "rep", "st", "mt", "fig", "no"}
_STARTER = {"i", "i’m", "he", "she", "it", "we", "they", "this", "that", "the",
            "these", "those", "then", "however", "next", "what", "when", "who", "here"}
_CLAUSE = re.compile(
    r"[;:](?=\s)|—|\s–(?=\s)|,(?=\s+(?:and|but|so|yet|as|after|before|which|where|who|"
    r"when|while|because|although|though|if|according|including|following|with)\b)"
    r"|\s+(?=(?:because|although|whereas|unless|even though)\s)", re.I)
_COORDINATORS = {"and", "but", "yet", "because", "although", "while", "when", "whereas", "unless"}
_PREPOSITIONS = {"across", "after", "along", "around", "at", "before", "between", "by",
                 "during", "for", "from", "in", "into", "near", "on", "through",
                 "throughout", "toward", "under", "with", "without"}


def _language(text):
    han = _HAN.search(text)
    latin = _LATIN.search(text)
    if re.search(r"[\u3040-\u30ff\uac00-\ud7af\u0400-\u052f]", text):
        return "Auto"
    if han and not latin:
        return "Chinese"
    if latin and not han:
        return "English"
    return "Auto"


def _ends_sentence(text, match):
    end = match.end()
    if end == len(text):
        return True
    mark = match["mark"]
    if mark != ".":
        return True
    if not text[end].isspace() and not _HAN.match(text, end):
        return False  # internal periods in numbers, acronyms, domains, and initials
    before = text[max(0, match.start() - 30):match.start()]
    after = text[end:end + 40].lstrip()
    if not after:
        return True
    if before.strip().isdigit():  # the period in a numbered list marker
        return False
    word = re.search(r"[A-Za-z]+$", before)
    if not word:
        return True
    if word[0].lower() in _TITLE:
        return False
    if re.search(r"(?:^|\W)(?:[A-Za-z]\.)+[A-Za-z]$", before):
        next_word = _WORD.search(after)
        return bool(match["closers"] or (
            next_word and after[0].isupper() and next_word[0].lower() in _STARTER))
    if len(word[0]) == 1 and word[0].isupper() and after[0].isupper():
        return False  # a personal initial
    if word[0].lower() in {"etc", "inc", "jr", "sr", "vs", "dept", "approx",
                           "jan", "feb", "mar", "apr", "jun", "jul", "aug", "sep",
                           "sept", "oct", "nov", "dec"}:
        return after[0].isupper()
    return True


def _sentences(text):
    start = 0
    for match in _ENDING.finditer(text):
        if _ends_sentence(text, match):
            yield text[start:match.end()].strip()
            start = match.end()
    if start < len(text):
        yield text[start:].strip()


def _heading(line, following):
    if _HEADING.match(line):
        return True
    if not following or _LIST.match(line) or not line[0].isupper():
        return False
    if not (following[0].isupper() or _LIST.match(following) or _HAN.match(following)):
        return False
    words = _WORD.findall(line)
    return (0 < len(words) <= 5 and line[-1].isalnum()
            and words[-1].lower() not in {"a", "an", "the", "of", "to", "and", "or", "in", "for", "at"})


def _blocks(text):
    """Join soft-wrapped lines, retaining pauses around sections and list items."""
    lines = [line.strip() for line in text.splitlines()]
    current = []
    pending_gap = 0.
    for index, line in enumerate(lines):
        if not line:
            pending_gap = .48
            continue
        following = lines[index + 1] if index + 1 < len(lines) else ""
        heading = _heading(line, following)
        item = _LIST.match(line)
        if current and (pending_gap or heading or item):
            yield " ".join(current), max(pending_gap, .46 if heading else .34)
            current = []
        pending_gap = 0.
        if heading:
            yield _HEADING.sub("", line), .46
        else:
            if item and not line[0].isdigit():
                line = line[item.end():]
            current.append(line)
            # A newline after a complete sentence usually starts a paragraph.
            if following and re.search(r"[.?!。！？][\"”’）)\]」』]*$", line):
                full = line + " " + following
                end = next((m for m in _ENDING.finditer(line) if m.end() == len(line)), None)
                if end and _ends_sentence(full, end):
                    pending_gap = .36
    if current:
        yield " ".join(current), 0.


def _language_spans(sentence):
    """Switch at a comma only when it separates Chinese and English clauses."""
    clauses = [part for part in re.split(r"(?<=[，；：;])|(?<=,)(?=\s)", sentence) if part.strip()]
    start = 0
    for i in range(1, len(clauses)):
        if {_language(clauses[i - 1]), _language(clauses[i])} == {"Chinese", "English"}:
            yield "".join(clauses[start:i]).strip()
            start = i
    yield "".join(clauses[start:]).strip()


def _at_clauses(text):
    starts = [word.start() for word in _WORD.finditer(text)]
    if len(starts) <= 27:
        yield text
        return
    candidates = [(bisect_left(starts, m.end()), m.end()) for m in _CLAUSE.finditer(text)]
    start_word = start = 0
    for index, (words, cut) in enumerate(candidates):
        if len(starts) - start_word <= 27:
            break
        if words - start_word < 5 or len(starts) - words < 5:
            continue
        # Take the grammatical boundary closest to a 17-word breath group.
        if index + 1 < len(candidates):
            following = candidates[index + 1][0]
            if len(starts) - following >= 5 and abs(following - start_word - 17) < abs(words - start_word - 17):
                continue
        yield text[start:cut].strip()
        start_word, start = words, cut
    yield text[start:].strip()


def _english_clauses(text):
    for clause in _at_clauses(text):
        words = list(re.finditer(r"\S+", clause))
        first = 0
        while len(words) - first > 52:
            # Unpunctuated transcripts may span a whole page. Look near a natural
            # breath length, leaving room for at least eight words in the tail.
            last = min(first + 52, len(words) - 8)
            choices = range(first + 30, last + 1)
            def rank(index):
                word = words[index][0].lower()
                priority = 0 if word in _COORDINATORS else 1 if word in _PREPOSITIONS else 2
                return priority, abs(index - first - 43)
            cut = min(choices, key=rank)
            yield clause[words[first].start():words[cut].start()].strip()
            first = cut
        yield clause[words[first].start():] if words else clause


def _chinese_clauses(text):
    start = 0
    while len(text) - start > 40:
        stop = min(start + 46, len(text) - 6)
        breaks = [m.end() for m in re.compile(r"[，、；：,;:]").finditer(text, start, stop)]
        if breaks:
            cut = min(breaks, key=lambda p: abs(p - start - 28))
        elif len(text) - start > 60:
            # Restrict the fallback to adjacent Han characters to preserve Latin words.
            cut = next((p for p in range(stop, start + 20, -1)
                        if _HAN.match(text, p - 1) and _HAN.match(text, p)), None)
            if cut is None:
                break
        else:
            break
        yield text[start:cut].strip()
        start = cut
    yield text[start:].strip()


def plan(text):
    """Yield (spoken text, Qwen language, pause in seconds after this unit)."""
    previous = None
    for block, paragraph_pause in _blocks(text):
        for sentence in _sentences(block):
            for span in _language_spans(sentence):
                splitter = _chinese_clauses if _HAN.search(span) else _english_clauses
                for part in splitter(span):
                    if not part:
                        continue
                    if previous:
                        yield previous
                    previous = part, _language(part), .10
            if previous:
                previous = (*previous[:2], .23)
        if previous:
            previous = (*previous[:2], max(previous[2], paragraph_pause))
    if previous:
        yield (*previous[:2], 0.)
