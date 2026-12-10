package com.cypressit.cyvault.feature.vault.assistant.domain.model

/** The assistant's answer to one question, with what it cost when the API says. */
data class AssistantAnswer(val text: String, val usage: AssistantUsage? = null)

/** The tokens one answer used, over all its model calls, and their cost. */
data class AssistantUsage(
    val inputTokens: Int,
    /** Part of [inputTokens], charged at a lower price. */
    val cachedInputTokens: Int,
    val outputTokens: Int,
    val totalTokens: Int,
    val cost: Double,
    val currency: String,
)

/** The API's own limit on a question. */
object AssistantQuestion {
    const val MAX_LENGTH = 1000
}
