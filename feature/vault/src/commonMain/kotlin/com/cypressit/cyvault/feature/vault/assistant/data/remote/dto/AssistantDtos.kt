package com.cypressit.cyvault.feature.vault.assistant.data.remote.dto

import kotlinx.serialization.SerialName
import kotlinx.serialization.Serializable

@Serializable
data class AssistantRequestDto(
    /** 1–1000 characters. */
    @SerialName("question") val question: String,
    /** Earlier turns of the conversation, oldest first. */
    @SerialName("history") val history: List<AssistantTurnDto> = emptyList(),
    /** A GUID picked once per question; the API answers a repeat within 10 minutes with 409. */
    @SerialName("requestId") val requestId: String? = null,
)

/** The body of an API error, e.g. `{ "error": "rate_limited", "message": "…" }`. */
@Serializable
data class AssistantErrorDto(
    @SerialName("error") val error: String? = null,
    @SerialName("message") val message: String? = null,
)

@Serializable
data class AssistantTurnDto(
    @SerialName("question") val question: String,
    @SerialName("answer") val answer: String,
)

@Serializable
data class AssistantResponseDto(
    @SerialName("answer") val answer: String,
    /** Rates the answer. Missing from APIs older than feedback, and when the API couldn't keep the answer. */
    @SerialName("answerId") val answerId: String? = null,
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

@Serializable
data class AssistantFeedbackRequestDto(
    @SerialName("answerId") val answerId: String,
    /** "up" or "down". */
    @SerialName("rating") val rating: String,
    /** Only with "down", and only when the user agreed to share the chat. */
    @SerialName("sharedChat") val sharedChat: SharedChatDto? = null,
)

@Serializable
data class SharedChatDto(
    @SerialName("question") val question: String,
    @SerialName("answer") val answer: String,
    /** The earlier turns sent with the question, oldest first. */
    @SerialName("history") val history: List<AssistantTurnDto> = emptyList(),
)
