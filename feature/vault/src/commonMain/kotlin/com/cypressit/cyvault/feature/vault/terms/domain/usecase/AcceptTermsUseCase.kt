package com.cypressit.cyvault.feature.vault.terms.domain.usecase

import com.cypressit.cyvault.feature.vault.terms.domain.model.TERMS_VERSION
import com.cypressit.cyvault.feature.vault.terms.domain.model.TermsAcceptance
import com.cypressit.cyvault.feature.vault.terms.domain.repository.TermsRepository
import kotlin.time.Clock

class AcceptTermsUseCase(
    private val repository: TermsRepository,
    private val clock: Clock = Clock.System,
) {
    /** Saves that the current [TERMS_VERSION] was accepted now. */
    suspend operator fun invoke(): Result<Unit> =
        repository.saveAcceptance(TermsAcceptance(version = TERMS_VERSION, acceptedAt = clock.now()))
}
