package com.cypressit.cyvault.feature.vault.assistant.presentation.mapper

/** An answer without its Markdown marks, and the parts of it that were bold. */
data class StyledAnswer(val text: String, val bold: List<IntRange>)

/**
 * The bit of Markdown the model still writes in short answers: **bold** (and __bold__), `code`,
 * # headings and "- " or "* " bullets. Marks are removed; bold parts are kept as ranges of the
 * result. Anything else stays as written, so a lone * or _ in an answer isn't lost.
 */
fun parseAnswerMarkdown(markdown: String): StyledAnswer {
    val out = StringBuilder()
    val bold = mutableListOf<IntRange>()

    markdown.lines().forEachIndexed { index, rawLine ->
        if (index > 0) out.append('\n')
        val line = rawLine
            .replace(HEADING, "")
            .replace(BULLET) { "${it.groupValues[1]}• " }

        var i = 0
        while (i < line.length) {
            val boldMark = BOLD_MARKS.firstOrNull { line.startsWith(it, i) }
            if (boldMark != null) {
                val end = line.indexOf(boldMark, i + boldMark.length)
                if (end > i + boldMark.length) {
                    val start = out.length
                    out.append(line, i + boldMark.length, end)
                    bold += start until out.length
                    i = end + boldMark.length
                    continue
                }
            }
            if (line[i] == '`') {
                val end = line.indexOf('`', i + 1)
                if (end > i + 1) {
                    out.append(line, i + 1, end)
                    i = end + 1
                    continue
                }
            }
            out.append(line[i])
            i++
        }
    }
    return StyledAnswer(out.toString(), bold)
}

private val BOLD_MARKS = listOf("**", "__")
private val HEADING = Regex("""^\s{0,3}#{1,6}\s+""")
private val BULLET = Regex("""^(\s*)[-*]\s+""")
