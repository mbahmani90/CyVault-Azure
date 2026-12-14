package com.cypressit.cyvault.feature.vault.terms.presentation.viewmodel

sealed interface TermsEffect {
    /** The current terms are accepted (just now, or before on this device): go on to the app's normal start. */
    data object Continue : TermsEffect

    /** The acceptance wasn't saved; the user can try again. */
    data object SaveFailed : TermsEffect
}
