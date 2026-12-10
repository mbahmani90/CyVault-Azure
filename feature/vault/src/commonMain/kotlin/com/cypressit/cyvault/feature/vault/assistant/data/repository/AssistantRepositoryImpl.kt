package com.cypressit.cyvault.feature.vault.assistant.data.repository

import com.cypressit.cyvault.core.coroutines.runSuspendCatching
import com.cypressit.cyvault.feature.vault.assistant.data.mapper.toAssistantRequestDto
import com.cypressit.cyvault.feature.vault.assistant.data.mapper.toDomain
import com.cypressit.cyvault.feature.vault.assistant.data.mapper.toFeedbackRequestDto
import com.cypressit.cyvault.feature.vault.assistant.data.remote.AssistantApiService
import com.cypressit.cyvault.feature.vault.assistant.domain.model.AnswerRating
import com.cypressit.cyvault.feature.vault.assistant.domain.model.AssistantAnswer
import com.cypressit.cyvault.feature.vault.assistant.domain.model.AssistantTurn
import com.cypressit.cyvault.feature.vault.assistant.domain.model.SharedChat
import com.cypressit.cyvault.feature.vault.assistant.domain.repository.AssistantRepository
import com.cypressit.cyvault.feature.vault.assistant.domain.repository.AssistantTimeoutException
import io.ktor.client.plugins.HttpRequestTimeoutException

class AssistantRepositoryImpl(
    private val apiService: AssistantApiService,
) : AssistantRepository {

    override suspend fun ask(question: String, history: List<AssistantTurn>): Result<AssistantAnswer> =
        runSuspendCatching {
            try {
                apiService.ask(question.toAssistantRequestDto(history)).toDomain()
            } catch (e: HttpRequestTimeoutException) {
                // The app gave up waiting: the same as the API's own timeout to the user.
                throw AssistantTimeoutException()
            }
        }

    override suspend fun rate(answerId: String, rating: AnswerRating, sharedChat: SharedChat?): Result<Unit> =
        runSuspendCatching { apiService.rate(rating.toFeedbackRequestDto(answerId, sharedChat)) }
}
