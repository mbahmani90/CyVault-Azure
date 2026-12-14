package com.cypressit.cyvault.feature.vault.assistant.domain.model

/**
 * The assistant's answer to one question, with what it cost when the API says. [id] rates it; null
 * when the API couldn't keep it, and then it can't be rated.
 */
data class AssistantAnswer(val text: String, val usage: AssistantUsage? = null, val id: String? = null)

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

/** The user's verdict on one answer. */
enum class AnswerRating { Like, Dislike }

/**
 * A chat the user agreed to share with a dislike: the earlier turns sent with the question
 * (oldest first), the question and the answer.
 */
data class SharedChat(val history: List<AssistantTurn>, val question: String, val answer: String)

/** A chat model the user may pick for the assistant: [id] is sent with questions, [label] is shown. */
data class AssistantModel(val id: String, val label: String)

/**
 * The models the user may pick. [defaultId] is the one the API uses when none is sent; [selectedId] is the
 * one questions go to: the user's saved choice when it's still offered, otherwise [defaultId].
 */
data class AssistantModels(
    val defaultId: String,
    val models: List<AssistantModel>,
    val selectedId: String = defaultId,
)

/** The API's own limits on a question and the conversation sent with it. */
object AssistantQuestion {
    const val MAX_LENGTH = 1000

    /** The most earlier turns sent with a question: enough for follow-ups, few tokens. */
    const val MAX_HISTORY_TURNS = 6

    /** An earlier answer longer than this is cut before it's sent. */
    const val MAX_ANSWER_LENGTH = 4000
}

/** The last few turns, each answer cut to the API's limit: what the API is sent with a question. */
fun List<AssistantTurn>.forApi(): List<AssistantTurn> =
    takeLast(AssistantQuestion.MAX_HISTORY_TURNS).map {
        it.copy(answer = it.answer.take(AssistantQuestion.MAX_ANSWER_LENGTH))
    }
