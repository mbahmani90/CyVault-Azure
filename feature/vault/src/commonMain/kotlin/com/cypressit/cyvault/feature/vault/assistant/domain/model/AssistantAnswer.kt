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

/** One earlier question and its answer, sent with a new question so follow-ups make sense. */
data class AssistantTurn(val question: String, val answer: String)

/** The API's own limits on a question and the conversation sent with it. */
object AssistantQuestion {
    const val MAX_LENGTH = 1000

    /** The most earlier turns sent with a question: enough for follow-ups, few tokens. */
    const val MAX_HISTORY_TURNS = 6

    /** An earlier answer longer than this is cut before it's sent. */
    const val MAX_ANSWER_LENGTH = 4000
}
