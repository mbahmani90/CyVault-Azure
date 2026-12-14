package com.cypressit.cyvault.feature.vault.terms.presentation.mapper

import com.cypressit.cyvault.feature.vault.terms.domain.model.TermsSection
import com.cypressit.cyvault.feature.vault.terms.presentation.model.TermsSectionUi
import cyvault.vault.generated.resources.Res
import cyvault.vault.generated.resources.terms_section_about_body
import cyvault.vault.generated.resources.terms_section_about_title
import cyvault.vault.generated.resources.terms_section_not_advice_body
import cyvault.vault.generated.resources.terms_section_not_advice_title
import kotlin.test.Test
import kotlin.test.assertEquals

class TermsSectionMapperTest {

    @Test
    fun eachSection_hasItsOwnTitleAndBody() {
        val sections = TermsSection.entries.toUi()

        assertEquals(TermsSection.entries.size, sections.map { it.title }.toSet().size)
        assertEquals(TermsSection.entries.size, sections.map { it.body }.toSet().size)
    }

    @Test
    fun sections_keepTheirOrder() {
        val sections = listOf(TermsSection.AboutService, TermsSection.NotInvestmentAdvice).toUi()

        assertEquals(
            listOf(
                TermsSectionUi(Res.string.terms_section_about_title, Res.string.terms_section_about_body),
                TermsSectionUi(Res.string.terms_section_not_advice_title, Res.string.terms_section_not_advice_body),
            ),
            sections,
        )
    }
}
