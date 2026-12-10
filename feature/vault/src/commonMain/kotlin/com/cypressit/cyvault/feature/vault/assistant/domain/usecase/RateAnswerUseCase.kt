package com.cypressit.cyvault.feature.vault.assistant.domain.usecase

import com.cypressit.cyvault.feature.vault.assistant.domain.model.AnswerRating
import com.cypressit.cyvault.feature.vault.assistant.domain.model.AssistantQuestion
import com.cypressit.cyvault.feature.vault.assistant.domain.model.SharedChat
import com.cypressit.cyvault.feature.vault.assistant.domain.model.forApi
import com.cypressit.cyvault.feature.vault.assistant.domain.repository.AssistantRepository

class RateAnswerUseCase(private val repository: AssistantRepository) {
    /**
     * Saves the user's [rating] of the answer [answerId]. A [sharedChat] goes only with a dislike, cut
     * as it was when the question was sent: the last few turns and each answer within the API's limit.
     */
    suspend operator fun invoke(answerId: String, rating: AnswerRating, sharedChat: SharedChat? = null): Result<Unit> {
        val chat = sharedChat?.takeIf { rating == AnswerRating.Dislike }?.let {
            it.copy(history = it.history.forApi(), answer = it.answer.take(AssistantQuestion.MAX_ANSWER_LENGTH))
        }
        return repository.rate(answerId, rating, chat)
    }
}
