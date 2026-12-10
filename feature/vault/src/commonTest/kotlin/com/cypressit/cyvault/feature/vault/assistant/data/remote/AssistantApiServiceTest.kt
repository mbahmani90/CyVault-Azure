package com.cypressit.cyvault.feature.vault.assistant.data.remote

import com.cypressit.cyvault.feature.vault.assistant.data.remote.dto.AssistantFeedbackRequestDto
import com.cypressit.cyvault.feature.vault.assistant.data.remote.dto.AssistantRequestDto
import com.cypressit.cyvault.feature.vault.assistant.data.remote.dto.SharedChatDto
import com.cypressit.cyvault.feature.vault.assistant.domain.repository.AssistantBusyException
import com.cypressit.cyvault.feature.vault.assistant.domain.repository.AssistantTimeoutException
import com.cypressit.cyvault.feature.vault.fake.FakeAuthClient
import com.cypressit.cyvault.feature.vault.home.data.remote.CyVaultApiConfig
import io.ktor.client.HttpClient
import io.ktor.client.engine.mock.MockEngine
import io.ktor.client.engine.mock.MockRequestHandleScope
import io.ktor.client.engine.mock.respond
import io.ktor.client.plugins.HttpTimeout
import io.ktor.client.plugins.contentnegotiation.ContentNegotiation
import io.ktor.client.request.HttpRequestData
import io.ktor.client.request.HttpResponseData
import io.ktor.http.HttpHeaders
import io.ktor.http.HttpMethod
import io.ktor.http.HttpStatusCode
import io.ktor.http.content.TextContent
import io.ktor.http.headersOf
import io.ktor.serialization.kotlinx.json.json
import kotlinx.coroutines.test.runTest
import kotlinx.serialization.json.Json
import kotlinx.serialization.json.jsonObject
import kotlinx.serialization.json.jsonPrimitive
import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertFailsWith

class AssistantApiServiceTest {

    private val requests = mutableListOf<HttpRequestData>()
    private val authClient = FakeAuthClient()

    private fun api(handler: suspend MockRequestHandleScope.(HttpRequestData) -> HttpResponseData) =
        AssistantApiService(
            client = HttpClient(
                MockEngine { request ->
                    requests += request
                    handler(request)
                },
            ) {
                install(ContentNegotiation) { json(Json { ignoreUnknownKeys = true }) }
                install(HttpTimeout)
            },
            authClient = authClient,
            config = CyVaultApiConfig(baseUrl = "https://api.test/api", appIdUri = "api://test-api"),
        )

    @Test
    fun ask_postsTheQuestionWithABalanceScopeTokenAndReturnsTheAnswer() = runTest {
        val answer = api {
            respond(
                """{"answer":"12.50 EUR"}""",
                HttpStatusCode.OK,
                headersOf(HttpHeaders.ContentType, "application/json"),
            )
        }.ask(AssistantRequestDto("Fruit this month?"))

        val request = requests.single()
        assertEquals(HttpMethod.Post, request.method)
        assertEquals("https://api.test/api/me/assistant", request.url.toString())
        assertEquals("Bearer test-token", request.headers[HttpHeaders.Authorization])
        assertEquals(listOf(listOf("api://test-api/Balance.ReadWrite")), authClient.requestedScopes)
        val body = Json.parseToJsonElement((request.body as TextContent).text).jsonObject
        assertEquals("Fruit this month?", body.getValue("question").jsonPrimitive.content)
        assertEquals("12.50 EUR", answer.answer)
    }

    @Test
    fun ask_serviceUnavailable_throwsBusy() = runTest {
        assertFailsWith<AssistantBusyException> {
            api { respond("", HttpStatusCode.ServiceUnavailable) }.ask(AssistantRequestDto("Fruit?"))
        }
    }

    @Test
    fun ask_gatewayTimeout_throwsTimeout() = runTest {
        assertFailsWith<AssistantTimeoutException> {
            api { respond("", HttpStatusCode.GatewayTimeout) }.ask(AssistantRequestDto("Fruit?"))
        }
    }

    @Test
    fun ask_otherError_throws() = runTest {
        val error = assertFailsWith<Exception> {
            api { respond("", HttpStatusCode.BadGateway) }.ask(AssistantRequestDto("Fruit?"))
        }
        assertEquals("Assistant request failed (502)", error.message)
    }

    @Test
    fun rate_postsTheFeedbackWithABalanceScopeToken() = runTest {
        api { respond("", HttpStatusCode.NoContent) }.rate(
            AssistantFeedbackRequestDto(
                answerId = "answer-1",
                rating = "down",
                sharedChat = SharedChatDto(question = "October?", answer = "12 EUR."),
            ),
        )

        val request = requests.single()
        assertEquals(HttpMethod.Post, request.method)
        assertEquals("https://api.test/api/me/assistant/feedback", request.url.toString())
        assertEquals("Bearer test-token", request.headers[HttpHeaders.Authorization])
        assertEquals(listOf(listOf("api://test-api/Balance.ReadWrite")), authClient.requestedScopes)
        val body = Json.parseToJsonElement((request.body as TextContent).text).jsonObject
        assertEquals("answer-1", body.getValue("answerId").jsonPrimitive.content)
        assertEquals("down", body.getValue("rating").jsonPrimitive.content)
        assertEquals("October?", body.getValue("sharedChat").jsonObject.getValue("question").jsonPrimitive.content)
    }

    @Test
    fun rate_notFound_throws() = runTest {
        val error = assertFailsWith<Exception> {
            api { respond("", HttpStatusCode.NotFound) }.rate(AssistantFeedbackRequestDto("answer-1", "up"))
        }
        assertEquals("Assistant feedback failed (404)", error.message)
    }
}
