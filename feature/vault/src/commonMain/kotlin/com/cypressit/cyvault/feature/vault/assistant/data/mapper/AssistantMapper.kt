package com.cypressit.cyvault.feature.vault.assistant.data.mapper

import com.cypressit.cyvault.feature.vault.assistant.data.remote.dto.AssistantFeedbackRequestDto
import com.cypressit.cyvault.feature.vault.assistant.data.remote.dto.AssistantRequestDto
import com.cypressit.cyvault.feature.vault.assistant.data.remote.dto.AssistantResponseDto
import com.cypressit.cyvault.feature.vault.assistant.data.remote.dto.AssistantTurnDto
import com.cypressit.cyvault.feature.vault.assistant.data.remote.dto.AssistantUsageDto
import com.cypressit.cyvault.feature.vault.assistant.data.remote.dto.SharedChatDto
import com.cypressit.cyvault.feature.vault.assistant.domain.model.AnswerRating
import com.cypressit.cyvault.feature.vault.assistant.domain.model.AssistantAnswer
import com.cypressit.cyvault.feature.vault.assistant.domain.model.AssistantTurn
import com.cypressit.cyvault.feature.vault.assistant.domain.model.AssistantUsage
import com.cypressit.cyvault.feature.vault.assistant.domain.model.SharedChat

fun AssistantResponseDto.toDomain(): AssistantAnswer =
    AssistantAnswer(text = answer.trim(), usage = usage?.toDomain(), id = answerId)

fun AssistantUsageDto.toDomain(): AssistantUsage = AssistantUsage(
    inputTokens = inputTokens,
    cachedInputTokens = cachedInputTokens,
    outputTokens = outputTokens,
    totalTokens = totalTokens,
    cost = cost,
    currency = currency,
)

fun String.toAssistantRequestDto(history: List<AssistantTurn> = emptyList()): AssistantRequestDto =
    AssistantRequestDto(question = this, history = history.map { it.toDto() })

fun AssistantTurn.toDto(): AssistantTurnDto = AssistantTurnDto(question = question, answer = answer)

fun AnswerRating.toDto(): String = when (this) {
    AnswerRating.Like -> "up"
    AnswerRating.Dislike -> "down"
}

fun SharedChat.toDto(): SharedChatDto =
    SharedChatDto(question = question, answer = answer, history = history.map { it.toDto() })

fun AnswerRating.toFeedbackRequestDto(answerId: String, sharedChat: SharedChat?): AssistantFeedbackRequestDto =
    AssistantFeedbackRequestDto(answerId = answerId, rating = toDto(), sharedChat = sharedChat?.toDto())
