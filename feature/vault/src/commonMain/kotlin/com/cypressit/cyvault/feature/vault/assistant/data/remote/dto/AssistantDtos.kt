package com.cypressit.cyvault.feature.vault.assistant.data.remote.dto

import kotlinx.serialization.SerialName
import kotlinx.serialization.Serializable

@Serializable
data class AssistantRequestDto(
    /** 1–1000 characters. */
    @SerialName("question") val question: String,
    /** Earlier turns of the conversation, oldest first. */
    @SerialName("history") val history: List<AssistantTurnDto> = emptyList(),
)

@Serializable
data class AssistantTurnDto(
    @SerialName("question") val question: String,
    @SerialName("answer") val answer: String,
)

@Serializable
data class AssistantResponseDto(
    @SerialName("answer") val answer: String,
    /** Missing from APIs older than usage tracking. */
    @SerialName("usage") val usage: AssistantUsageDto? = null,
)

/** The tokens one answer used and what they cost. Cached input tokens are part of the input tokens. */
@Serializable
data class AssistantUsageDto(
    @SerialName("inputTokens") val inputTokens: Int,
    @SerialName("cachedInputTokens") val cachedInputTokens: Int,
    @SerialName("outputTokens") val outputTokens: Int,
    @SerialName("totalTokens") val totalTokens: Int,
    @SerialName("cost") val cost: Double,
    @SerialName("currency") val currency: String,
)
