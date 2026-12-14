package com.cypressit.cyvault.feature.vault.assistant.data.remote

import com.cypressit.cyvault.feature.vault.assistant.data.remote.dto.AssistantFeedbackRequestDto
import com.cypressit.cyvault.feature.vault.assistant.data.remote.dto.AssistantRequestDto
import com.cypressit.cyvault.feature.vault.assistant.data.remote.dto.SharedChatDto
import com.cypressit.cyvault.feature.vault.assistant.domain.repository.AssistantBudgetExceededException
import com.cypressit.cyvault.feature.vault.assistant.domain.repository.AssistantBusyException
import com.cypressit.cyvault.feature.vault.assistant.domain.repository.AssistantDuplicateRequestException
import com.cypressit.cyvault.feature.vault.assistant.domain.repository.AssistantRateLimitedException
import com.cypressit.cyvault.feature.vault.assistant.domain.repository.AssistantTimeoutException
import com.cypressit.cyvault.feature.vault.assistant.domain.repository.AssistantUnknownModelException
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
import kotlin.test.assertFalse
import kotlin.test.assertNull
import kotlin.time.Duration.Companion.seconds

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
                // As the app's client: defaults are encoded.
                install(ContentNegotiation) {
                    json(
                        Json {
                            ignoreUnknownKeys = true
                            encodeDefaults = true
                        },
                    )
                }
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
    fun ask_sendsTheRequestId() = runTest {
        api {
            respond(
                """{"answer":"12.50 EUR"}""",
                HttpStatusCode.OK,
                headersOf(HttpHeaders.ContentType, "application/json"),
            )
        }.ask(AssistantRequestDto("Fruit?", requestId = "0f8fad5b-d9cb-469f-a165-70867728950e"))

        val body = Json.parseToJsonElement((requests.single().body as TextContent).text).jsonObject
        assertEquals("0f8fad5b-d9cb-469f-a165-70867728950e", body.getValue("requestId").jsonPrimitive.content)
    }

    private fun tooManyRequests(body: String, retryAfter: String?) = api {
        val headers = buildList {
            add(HttpHeaders.ContentType to listOf("application/json"))
            retryAfter?.let { add(HttpHeaders.RetryAfter to listOf(it)) }
        }
        respond(body, HttpStatusCode.TooManyRequests, headersOf(*headers.toTypedArray()))
    }

    @Test
    fun ask_tooManyRequests_rateLimited_throwsRateLimitedWithRetryAfter() = runTest {
        val error = assertFailsWith<AssistantRateLimitedException> {
            tooManyRequests("""{"error":"rate_limited","message":"Slow down."}""", "30")
                .ask(AssistantRequestDto("Fruit?"))
        }
        assertEquals(30.seconds, error.retryAfter)
    }

    @Test
    fun ask_tooManyRequests_budgetExceeded_throwsBudgetExceededWithRetryAfter() = runTest {
        val error = assertFailsWith<AssistantBudgetExceededException> {
            tooManyRequests("""{"error":"budget_exceeded","message":"Used up."}""", "7200")
                .ask(AssistantRequestDto("Fruit?"))
        }
        assertEquals(7200.seconds, error.retryAfter)
    }

    @Test
    fun ask_tooManyRequests_unknownBodyAndNoRetryAfter_throwsRateLimitedWithoutWait() = runTest {
        val error = assertFailsWith<AssistantRateLimitedException> {
            tooManyRequests("not json", retryAfter = null).ask(AssistantRequestDto("Fruit?"))
        }
        assertNull(error.retryAfter)
    }

    @Test
    fun ask_tooManyRequests_invalidRetryAfter_isNull() = runTest {
        val error = assertFailsWith<AssistantBudgetExceededException> {
            tooManyRequests("""{"error":"budget_exceeded"}""", "tomorrow").ask(AssistantRequestDto("Fruit?"))
        }
        assertNull(error.retryAfter)
    }

    @Test
    fun ask_conflict_throwsDuplicateRequest() = runTest {
        assertFailsWith<AssistantDuplicateRequestException> {
            api {
                respond("""{"error":"duplicate_request"}""", HttpStatusCode.Conflict)
            }.ask(AssistantRequestDto("Fruit?"))
        }
    }

    @Test
    fun ask_otherError_throws() = runTest {
        val error = assertFailsWith<Exception> {
            api { respond("", HttpStatusCode.BadGateway) }.ask(AssistantRequestDto("Fruit?"))
        }
        assertEquals("Assistant request failed (502)", error.message)
    }

    private fun answered() = api {
        respond("""{"answer":"12.50 EUR"}""", HttpStatusCode.OK, headersOf(HttpHeaders.ContentType, "application/json"))
    }

    private fun sentBody() = Json.parseToJsonElement((requests.single().body as TextContent).text).jsonObject

    @Test
    fun ask_withAModel_sendsIt() = runTest {
        answered().ask(AssistantRequestDto("Fruit?", model = "gpt-5.4"))

        assertEquals("gpt-5.4", sentBody().getValue("model").jsonPrimitive.content)
    }

    @Test
    fun ask_withoutAModel_leavesItOut() = runTest {
        answered().ask(AssistantRequestDto("Fruit?"))

        assertFalse("model" in sentBody())
    }

    @Test
    fun ask_badRequestUnknownModel_throwsUnknownModel() = runTest {
        assertFailsWith<AssistantUnknownModelException> {
            api {
                respond(
                    """{"error":"unknown_model","message":"model must be one of: gpt-5.4-mini"}""",
                    HttpStatusCode.BadRequest,
                    headersOf(HttpHeaders.ContentType, "application/json"),
                )
            }.ask(AssistantRequestDto("Fruit?", model = "gpt-old"))
        }
    }

    @Test
    fun ask_otherBadRequest_throwsAPlainFailure() = runTest {
        val error = assertFailsWith<Exception> {
            api { respond("""{"error":"invalid_request_id"}""", HttpStatusCode.BadRequest) }
                .ask(AssistantRequestDto("Fruit?"))
        }
        assertEquals("Assistant request failed (400)", error.message)
    }

    @Test
    fun models_getsTheListWithABalanceScopeToken() = runTest {
        val models = api {
            respond(
                """{"default":"gpt-5.4-mini","models":[{"id":"gpt-5.4-mini","label":"GPT-5.4 mini"},""" +
                    """{"id":"gpt-5.4","label":"GPT-5.4"}]}""",
                HttpStatusCode.OK,
                headersOf(HttpHeaders.ContentType, "application/json"),
            )
        }.models()

        val request = requests.single()
        assertEquals(HttpMethod.Get, request.method)
        assertEquals("https://api.test/api/me/assistant/models", request.url.toString())
        assertEquals("Bearer test-token", request.headers[HttpHeaders.Authorization])
        assertEquals(listOf(listOf("api://test-api/Balance.ReadWrite")), authClient.requestedScopes)
        assertEquals("gpt-5.4-mini", models.default)
        assertEquals(listOf("GPT-5.4 mini", "GPT-5.4"), models.models.map { it.label })
    }

    @Test
    fun models_error_throws() = runTest {
        val error = assertFailsWith<Exception> { api { respond("", HttpStatusCode.InternalServerError) }.models() }
        assertEquals("Assistant models failed (500)", error.message)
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
