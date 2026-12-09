package com.cypressit.cyvault.feature.vault.assistant.data.mapper

import com.cypressit.cyvault.feature.vault.assistant.data.remote.dto.AssistantRequestDto
import com.cypressit.cyvault.feature.vault.assistant.data.remote.dto.AssistantResponseDto
import com.cypressit.cyvault.feature.vault.assistant.domain.model.AssistantAnswer

fun AssistantResponseDto.toDomain(): AssistantAnswer = AssistantAnswer(text = answer.trim())

fun String.toAssistantRequestDto(): AssistantRequestDto = AssistantRequestDto(question = this)
