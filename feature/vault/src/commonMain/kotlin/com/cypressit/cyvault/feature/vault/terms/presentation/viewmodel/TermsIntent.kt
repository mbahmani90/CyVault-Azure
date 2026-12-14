package com.cypressit.cyvault.feature.vault.terms.presentation.viewmodel

sealed interface TermsIntent {
    /** The "I have read and accept" box ticked or cleared. */
    data class AgreedChanged(val agreed: Boolean) : TermsIntent

    /** The Accept button: saves the acceptance and goes on. */
    data object Accept : TermsIntent
}
