package com.cypressit.cyvault.core.di

import io.ktor.client.HttpClient
import io.ktor.client.engine.HttpClientEngine
import io.ktor.client.plugins.HttpTimeout
import io.ktor.client.plugins.contentnegotiation.ContentNegotiation
import io.ktor.client.plugins.logging.LogLevel
import io.ktor.client.plugins.logging.Logging
import io.ktor.http.HttpHeaders
import io.ktor.serialization.kotlinx.json.json
import kotlinx.serialization.json.Json
import org.koin.dsl.module

val networkModule = module {
    single<HttpClient> {
        HttpClient(get<HttpClientEngine>()) {
            install(ContentNegotiation) {
                json(
                    Json {
                        ignoreUnknownKeys = true
                        isLenient = true
                        encodeDefaults = true
                    },
                )
            }
            // No limits of its own: it only lets a request set a longer timeout, as the assistant's does.
            install(HttpTimeout)
            install(Logging) {
                level = LogLevel.BODY
                // Access tokens must never reach the log, even if the level is raised to ALL.
                sanitizeHeader { header -> header == HttpHeaders.Authorization }
            }
        }
    }
}
