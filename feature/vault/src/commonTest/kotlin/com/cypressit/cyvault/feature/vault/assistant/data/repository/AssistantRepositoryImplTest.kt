package com.cypressit.cyvault.feature.vault.assistant.data.repository

import com.cypressit.cyvault.feature.vault.assistant.data.remote.AssistantApiService
import com.cypressit.cyvault.feature.vault.assistant.domain.repository.AssistantRateLimitedException
import com.cypressit.cyvault.feature.vault.fake.FakeAuthClient
import com.cypressit.cyvault.feature.vault.home.data.remote.CyVaultApiConfig
import io.ktor.client.HttpClient
import io.ktor.client.engine.mock.MockEngine
import io.ktor.client.engine.mock.respond
import io.ktor.client.plugins.HttpTimeout
import io.ktor.client.plugins.contentnegotiation.ContentNegotiation
import io.ktor.client.request.HttpRequestData
import io.ktor.http.HttpHeaders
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
import kotlin.test.assertIs
import kotlin.test.assertNotEquals
import kotlin.test.assertTrue

class AssistantRepositoryImplTest {

    private val requests = mutableListOf<HttpRequestData>()

    /** Answers with [status]: 200 with an answer, or the error with its body. */
    private fun repository(status: () -> HttpStatusCode = { HttpStatusCode.OK }) = AssistantRepositoryImpl(
        AssistantApiService(
            client = HttpClient(
                MockEngine { request ->
                    requests += request
                    val code = status()
                    val body = if (code == HttpStatusCode.OK) ANSWER else RATE_LIMITED
                    respond(body, code, headersOf(HttpHeaders.ContentType, "application/json"))
                },
            ) {
                install(ContentNegotiation) { json(Json { ignoreUnknownKeys = true }) }
                install(HttpTimeout)
            },
            authClient = FakeAuthClient(),
            config = CyVaultApiConfig(baseUrl = "https://api.test/api", appIdUri = "api://test-api"),
        ),
    )

    private fun sentRequestIds(): List<String> = requests.map {
        Json.parseToJsonElement((it.body as TextContent).text).jsonObject.getValue("requestId").jsonPrimitive.content
    }

    @Test
    fun ask_sendsANewGuidWithEveryQuestion() = runTest {
        val repository = repository()

        repository.ask("Fruit?", emptyList())
        repository.ask("And cars?", emptyList())

        val ids = sentRequestIds()
        assertEquals(2, ids.size)
        ids.forEach { assertTrue(GUID.matches(it), it) }
        assertNotEquals(ids[0], ids[1])
    }

    @Test
    fun askAgain_afterAFailure_sendsAFreshId() = runTest {
        var calls = 0
        val repository = repository { if (calls++ == 0) HttpStatusCode.TooManyRequests else HttpStatusCode.OK }

        assertIs<AssistantRateLimitedException>(repository.ask("Fruit?", emptyList()).exceptionOrNull())
        assertEquals("12.50 EUR", repository.ask("Fruit?", emptyList()).getOrThrow().text)

        val ids = sentRequestIds()
        assertNotEquals(ids[0], ids[1])
    }

    private companion object {
        const val ANSWER = """{"answer":"12.50 EUR"}"""
        const val RATE_LIMITED = """{"error":"rate_limited"}"""
        val GUID = Regex("^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$")
    }
}
