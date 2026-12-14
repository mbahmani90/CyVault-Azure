package com.cypressit.cyvault.feature.vault.terms.domain.repository

import com.cypressit.cyvault.feature.vault.terms.domain.model.TermsAcceptance

/** The terms acceptance kept on this device. It belongs to the device, not to a signed-in user. */
interface TermsRepository {
    /** The saved acceptance; null when there's none or it can't be read. */
    suspend fun acceptance(): TermsAcceptance?

    suspend fun saveAcceptance(acceptance: TermsAcceptance): Result<Unit>
}
