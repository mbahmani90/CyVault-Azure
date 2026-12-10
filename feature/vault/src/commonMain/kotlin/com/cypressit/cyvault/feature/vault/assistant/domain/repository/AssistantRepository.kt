package com.cypressit.cyvault.feature.vault.assistant.domain.repository

import com.cypressit.cyvault.feature.vault.assistant.domain.model.AnswerRating
import com.cypressit.cyvault.feature.vault.assistant.domain.model.AssistantAnswer
import com.cypressit.cyvault.feature.vault.assistant.domain.model.AssistantTurn
import com.cypressit.cyvault.feature.vault.assistant.domain.model.SharedChat

/** Questions to the AI assistant about the user's own money. */
interface AssistantRepository {
    /**
     * The assistant's answer to [question], read after the earlier turns in [history]. Fails with [AssistantBusyException] or
     * [AssistantTimeoutException] when it can't answer now; asking again later may work.
     */
    suspend fun ask(question: String, history: List<AssistantTurn>): Result<AssistantAnswer>

    /**
     * Saves the user's [rating] of the answer [answerId]; a later rating replaces it. With a dislike,
     * [sharedChat] is the chat the user agreed to share, or null.
     */
    suspend fun rate(answerId: String, rating: AnswerRating, sharedChat: SharedChat?): Result<Unit>
}

/** The assistant is busy or not available in this environment. */
class AssistantBusyException : Exception("The assistant can't answer right now.")

/** The assistant didn't answer in time. */
class AssistantTimeoutException : Exception("The assistant took too long to answer.")
