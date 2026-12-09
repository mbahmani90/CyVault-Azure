package com.cypressit.cyvault.feature.vault.assistant.presentation.mapper

import com.cypressit.cyvault.feature.vault.assistant.domain.model.AssistantAnswer
import com.cypressit.cyvault.feature.vault.assistant.presentation.model.ChatMessageUi

fun AssistantAnswer.toChatMessage(id: Long): ChatMessageUi =
    ChatMessageUi(id = id, author = ChatMessageUi.Author.Assistant, text = text)

/** The user's question as it shows in the conversation. */
fun String.toQuestionMessage(id: Long): ChatMessageUi =
    ChatMessageUi(id = id, author = ChatMessageUi.Author.User, text = this)
