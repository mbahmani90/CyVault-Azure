package com.cypressit.cyvault.feature.vault.assistant.data.remote.dto

import kotlinx.serialization.SerialName
import kotlinx.serialization.Serializable

@Serializable
data class AssistantRequestDto(
    /** 1–1000 characters. */
    @SerialName("question") val question: String,
)

@Serializable
data class AssistantResponseDto(
    @SerialName("answer") val answer: String,
)
