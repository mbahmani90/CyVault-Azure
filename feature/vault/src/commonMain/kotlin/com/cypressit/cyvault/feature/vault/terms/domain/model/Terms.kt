package com.cypressit.cyvault.feature.vault.terms.domain.model

import kotlin.time.Instant

/**
 * The version of the terms and risk notice the app shows. Raise it whenever the text changes: a device whose
 * saved acceptance has another version shows the terms again on the next start.
 */
const val TERMS_VERSION: Int = 1

/** The sections of the current terms, in the order they're shown. */
enum class TermsSection {
    AboutService,
    NotInvestmentAdvice,
    NoGuarantee,
    YourResponsibility,
    DataAccuracy,
    Changes,
}

/** The user accepted the terms with [version] on this device at [acceptedAt]. */
data class TermsAcceptance(val version: Int, val acceptedAt: Instant)
