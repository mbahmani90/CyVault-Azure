package com.cypressit.cyvault.feature.vault.terms.presentation.viewmodel

import com.cypressit.cyvault.feature.vault.terms.presentation.model.TermsSectionUi

data class TermsState(
    /** The terms text, one entry per section, in order. */
    val sections: List<TermsSectionUi> = emptyList(),
    /** Opened again later to read: the text only, with a back arrow and nothing to accept. */
    val isReadOnly: Boolean = false,
    /** True while the saved acceptance is read on start: nothing shows until it's known. */
    val isChecking: Boolean = false,
    /** The "I have read and accept" box. */
    val isAgreed: Boolean = false,
    /** True while the acceptance is being saved. */
    val isSaving: Boolean = false,
) {
    val showsTerms: Boolean
        get() = !isChecking

    val showsAcceptance: Boolean
        get() = !isReadOnly && !isChecking

    val isAcceptEnabled: Boolean
        get() = showsAcceptance && isAgreed && !isSaving
}
