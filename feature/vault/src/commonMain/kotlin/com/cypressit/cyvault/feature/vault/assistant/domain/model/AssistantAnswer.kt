package com.cypressit.cyvault.feature.vault.assistant.domain.model

/** The assistant's answer to one question. */
data class AssistantAnswer(val text: String)

/** The API's own limit on a question. */
object AssistantQuestion {
    const val MAX_LENGTH = 1000
}
