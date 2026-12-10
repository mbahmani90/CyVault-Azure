package com.cypressit.cyvault.feature.vault.assistant.data.remote

import com.cypressit.cyvault.auth.AuthClient
import com.cypressit.cyvault.feature.vault.assistant.data.remote.dto.AssistantFeedbackRequestDto
import com.cypressit.cyvault.feature.vault.assistant.data.remote.dto.AssistantRequestDto
import com.cypressit.cyvault.feature.vault.assistant.data.remote.dto.AssistantResponseDto
import com.cypressit.cyvault.feature.vault.assistant.domain.repository.AssistantBusyException
import com.cypressit.cyvault.feature.vault.assistant.domain.repository.AssistantTimeoutException
import com.cypressit.cyvault.feature.vault.home.data.remote.CyVaultApiConfig
import io.ktor.client.HttpClient
import io.ktor.client.call.body
import io.ktor.client.plugins.timeout
import io.ktor.client.request.bearerAuth
import io.ktor.client.request.post
import io.ktor.client.request.setBody
import io.ktor.client.statement.HttpResponse
import io.ktor.http.ContentType
import io.ktor.http.HttpStatusCode
import io.ktor.http.contentType
import io.ktor.http.isSuccess

/**
 * The AI assistant on the CyVault Azure API. The API answers from the signed-in user's own
 * balances only: it finds the user from the access token, never from the request.
 */
class AssistantApiService(
    private val client: HttpClient,
    private val authClient: AuthClient,
    config: CyVaultApiConfig,
) {

    private val assistantUrl = "${config.baseUrl}/me/assistant"

    private val feedbackUrl = "${config.baseUrl}/me/assistant/feedback"

    /** The assistant reads the user's balances, so it needs the balance scope. */
    private val balanceScope = "${config.appIdUri}/Balance.ReadWrite"

    /**
     * The API's answer to [question], as sent. Throws [AssistantBusyException] when the API says it
     * can't answer now (busy or not set up) and [AssistantTimeoutException] when it took too long.
     */
    suspend fun ask(request: AssistantRequestDto): AssistantResponseDto =
        client.post(assistantUrl) {
            bearerAuth(authClient.accessToken(listOf(balanceScope)))
            contentType(ContentType.Application.Json)
            setBody(request)
            // The API may call the model several times for one answer: far longer than a normal request.
            timeout {
                requestTimeoutMillis = REQUEST_TIMEOUT_MILLIS
                socketTimeoutMillis = REQUEST_TIMEOUT_MILLIS
            }
        }.requireSuccess().body()

    /** Saves the user's like or dislike of an answer, and with a dislike maybe the shared chat. */
    suspend fun rate(request: AssistantFeedbackRequestDto) {
        val response = client.post(feedbackUrl) {
            bearerAuth(authClient.accessToken(listOf(balanceScope)))
            contentType(ContentType.Application.Json)
            setBody(request)
        }
        if (!response.status.isSuccess()) throw Exception("Assistant feedback failed (${response.status.value})")
    }

    private fun HttpResponse.requireSuccess(): HttpResponse {
        if (status == HttpStatusCode.ServiceUnavailable) throw AssistantBusyException()
        if (status == HttpStatusCode.GatewayTimeout) throw AssistantTimeoutException()
        if (!status.isSuccess()) throw Exception("Assistant request failed (${status.value})")
        return this
    }

    private companion object {
        const val REQUEST_TIMEOUT_MILLIS = 120_000L
    }
}
