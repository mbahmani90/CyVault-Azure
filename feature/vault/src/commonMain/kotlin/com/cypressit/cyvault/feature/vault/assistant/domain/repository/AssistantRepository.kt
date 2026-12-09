package com.cypressit.cyvault.feature.vault.assistant.domain.repository

import com.cypressit.cyvault.feature.vault.assistant.domain.model.AssistantAnswer

/** Questions to the AI assistant about the user's own money. */
interface AssistantRepository {
    /**
     * The assistant's answer to [question]. Fails with [AssistantBusyException] or
     * [AssistantTimeoutException] when it can't answer now; asking again later may work.
     */
    suspend fun ask(question: String): Result<AssistantAnswer>
}

/** The assistant is busy or not available in this environment. */
class AssistantBusyException : Exception("The assistant can't answer right now.")

/** The assistant didn't answer in time. */
class AssistantTimeoutException : Exception("The assistant took too long to answer.")
