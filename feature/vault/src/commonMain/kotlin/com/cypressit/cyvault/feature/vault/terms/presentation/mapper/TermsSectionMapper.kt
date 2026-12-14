package com.cypressit.cyvault.feature.vault.terms.presentation.mapper

import com.cypressit.cyvault.feature.vault.terms.domain.model.TermsSection
import com.cypressit.cyvault.feature.vault.terms.presentation.model.TermsSectionUi
import cyvault.vault.generated.resources.Res
import cyvault.vault.generated.resources.terms_section_about_body
import cyvault.vault.generated.resources.terms_section_about_title
import cyvault.vault.generated.resources.terms_section_changes_body
import cyvault.vault.generated.resources.terms_section_changes_title
import cyvault.vault.generated.resources.terms_section_data_accuracy_body
import cyvault.vault.generated.resources.terms_section_data_accuracy_title
import cyvault.vault.generated.resources.terms_section_no_guarantee_body
import cyvault.vault.generated.resources.terms_section_no_guarantee_title
import cyvault.vault.generated.resources.terms_section_not_advice_body
import cyvault.vault.generated.resources.terms_section_not_advice_title
import cyvault.vault.generated.resources.terms_section_responsibility_body
import cyvault.vault.generated.resources.terms_section_responsibility_title

fun TermsSection.toUi(): TermsSectionUi = when (this) {
    TermsSection.AboutService ->
        TermsSectionUi(Res.string.terms_section_about_title, Res.string.terms_section_about_body)
    TermsSection.NotInvestmentAdvice ->
        TermsSectionUi(Res.string.terms_section_not_advice_title, Res.string.terms_section_not_advice_body)
    TermsSection.NoGuarantee ->
        TermsSectionUi(Res.string.terms_section_no_guarantee_title, Res.string.terms_section_no_guarantee_body)
    TermsSection.YourResponsibility ->
        TermsSectionUi(Res.string.terms_section_responsibility_title, Res.string.terms_section_responsibility_body)
    TermsSection.DataAccuracy ->
        TermsSectionUi(Res.string.terms_section_data_accuracy_title, Res.string.terms_section_data_accuracy_body)
    TermsSection.Changes ->
        TermsSectionUi(Res.string.terms_section_changes_title, Res.string.terms_section_changes_body)
}

fun List<TermsSection>.toUi(): List<TermsSectionUi> = map { it.toUi() }
