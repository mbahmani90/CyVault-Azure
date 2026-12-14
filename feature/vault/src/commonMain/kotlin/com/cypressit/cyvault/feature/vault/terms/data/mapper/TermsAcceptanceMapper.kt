package com.cypressit.cyvault.feature.vault.terms.data.mapper

import com.cypressit.cyvault.feature.vault.terms.data.local.StoredTermsAcceptance
import com.cypressit.cyvault.feature.vault.terms.domain.model.TermsAcceptance
import kotlin.time.Instant

fun StoredTermsAcceptance.toDomain(): TermsAcceptance =
    TermsAcceptance(version = version, acceptedAt = Instant.fromEpochMilliseconds(acceptedAtEpochMillis))

fun TermsAcceptance.toStored(): StoredTermsAcceptance =
    StoredTermsAcceptance(version = version, acceptedAtEpochMillis = acceptedAt.toEpochMilliseconds())
