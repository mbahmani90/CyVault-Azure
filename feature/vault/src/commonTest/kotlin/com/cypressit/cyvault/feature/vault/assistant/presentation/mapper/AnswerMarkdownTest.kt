package com.cypressit.cyvault.feature.vault.assistant.presentation.mapper

import com.cypressit.cyvault.feature.vault.assistant.presentation.model.StyledAnswer
import kotlin.test.Test
import kotlin.test.assertEquals

class AnswerMarkdownTest {

    @Test
    fun boldMarks_areRemovedAndTheirTextIsBold() {
        val styled = parseAnswerMarkdown("IKEA purchases were on **2026-10-30** and __2026-11-02__.")

        assertEquals("IKEA purchases were on 2026-10-30 and 2026-11-02.", styled.text)
        assertEquals(listOf("2026-10-30", "2026-11-02"), styled.bold.map { styled.text.substring(it) })
    }

    @Test
    fun headingsBulletsAndCode_becomePlainText() {
        val styled = parseAnswerMarkdown("## Totals\n- Car: `120.00 EUR`\n* House: 211.50 EUR")

        assertEquals("Totals\n• Car: 120.00 EUR\n• House: 211.50 EUR", styled.text)
        assertEquals(emptyList(), styled.bold)
    }

    @Test
    fun unmatchedMarks_stayAsWritten() {
        assertEquals(StyledAnswer("2 * 3 = 6 and **open", emptyList()), parseAnswerMarkdown("2 * 3 = 6 and **open"))
    }
}
