package com.cypressit.cyvault.navigation

import androidx.compose.material3.Text
import androidx.compose.ui.test.ComposeUiTest
import androidx.compose.ui.test.ExperimentalTestApi
import androidx.compose.ui.test.assertIsDisplayed
import androidx.compose.ui.test.hasContentDescription
import androidx.compose.ui.test.onAllNodesWithText
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.performClick
import androidx.compose.ui.test.v2.runComposeUiTest
import androidx.navigation.NavHostController
import androidx.navigation.compose.NavHost
import androidx.navigation.compose.composable
import androidx.navigation.compose.rememberNavController
import com.cypressit.cyvault.auth.AuthClient
import com.cypressit.cyvault.auth.AuthUser
import com.cypressit.cyvault.auth.SignInStep
import com.cypressit.cyvault.feature.authentication.di.authModule
import com.cypressit.cyvault.feature.vault.terms.di.termsModule
import com.cypressit.cyvault.feature.vault.terms.domain.model.TERMS_VERSION
import com.cypressit.cyvault.feature.vault.terms.domain.model.TermsAcceptance
import com.cypressit.cyvault.feature.vault.terms.domain.repository.TermsRepository
import org.junit.After
import org.junit.Test
import org.junit.runner.RunWith
import org.koin.core.context.startKoin
import org.koin.core.context.stopKoin
import org.koin.dsl.module
import org.robolectric.RobolectricTestRunner
import kotlin.test.assertEquals
import kotlin.time.Instant

/** The app's start: the terms first when this device hasn't accepted the current version, sign-in otherwise. */
@OptIn(ExperimentalTestApi::class) // runComposeUiTest
@RunWith(RobolectricTestRunner::class)
class TermsNavigationTest {

    private val terms = InMemoryTermsRepository()

    private fun startDi(accepted: TermsAcceptance?) {
        terms.saved = accepted
        startKoin {
            modules(
                authModule,
                termsModule,
                // Replaces the DataStore-backed repository: no file on the JVM.
                module {
                    single<AuthClient> { SignedOutAuthClient }
                    single<TermsRepository> { terms }
                },
            )
        }
    }

    @After
    fun stopDi() = stopKoin()

    private lateinit var navController: NavHostController

    /** The app's graph as App() builds it, with the vault replaced by a plain screen. */
    private fun ComposeUiTest.showStart() {
        setContent {
            navController = rememberNavController()
            NavHost(navController = navController, startDestination = TermsRoute) {
                termsDestinations(navController)
                authGraph(navController)
                composable<VaultHomeRoute> { Text(HOME) }
            }
        }
        waitForIdle()
    }

    private fun ComposeUiTest.backStack(): List<String> = runOnIdle {
        navController.currentBackStack.value
            .mapNotNull { it.destination.route?.substringAfterLast('.')?.substringBefore('/')?.substringBefore('?') }
            .filter { it != AuthGraphRoute::class.simpleName }
    }

    // :app doesn't depend on :testtags, so the screens are found by their English text.
    private fun ComposeUiTest.awaitText(text: String) =
        waitUntil(timeoutMillis = 5_000) { onAllNodesWithText(text).fetchSemanticsNodes().isNotEmpty() }

    @Test
    fun notAccepted_startsAtTheTerms() = runComposeUiTest {
        startDi(accepted = null)
        showStart()

        awaitText(ACCEPT)
        assertEquals(listOf("TermsRoute"), backStack())
        onNodeWithText(SIGN_IN).assertDoesNotExist()
    }

    @Test
    fun olderVersionAccepted_startsAtTheTermsAgain() = runComposeUiTest {
        startDi(accepted = TermsAcceptance(TERMS_VERSION - 1, Instant.fromEpochMilliseconds(0)))
        showStart()

        awaitText(ACCEPT)
        assertEquals(listOf("TermsRoute"), backStack())
    }

    @Test
    fun accepting_savesAndReplacesTheTermsWithSignIn() = runComposeUiTest {
        startDi(accepted = null)
        showStart()
        awaitText(ACCEPT)

        onNodeWithText(AGREE).performClick()
        onNodeWithText(ACCEPT).performClick()
        awaitText(SIGN_IN)

        assertEquals(listOf("LoginRoute"), backStack())
        assertEquals(TERMS_VERSION, terms.saved?.version)
    }

    @Test
    fun accepted_skipsTheTerms() = runComposeUiTest {
        startDi(accepted = TermsAcceptance(TERMS_VERSION, Instant.fromEpochMilliseconds(0)))
        showStart()

        awaitText(SIGN_IN)
        assertEquals(listOf("LoginRoute"), backStack())
    }

    @Test
    fun termsNotice_isReadOnlyAndBackReturns() = runComposeUiTest {
        startDi(accepted = TermsAcceptance(TERMS_VERSION, Instant.fromEpochMilliseconds(0)))
        showStart()
        awaitText(SIGN_IN)

        runOnIdle { navController.navigate(TermsNoticeRoute) }
        awaitText(NOT_ADVICE)
        assertEquals(listOf("LoginRoute", "TermsNoticeRoute"), backStack())
        onNodeWithText(NOT_ADVICE).assertIsDisplayed()
        onNodeWithText(ACCEPT).assertDoesNotExist()

        onNode(hasContentDescription("Back")).performClick()
        awaitText(SIGN_IN)
        assertEquals(listOf("LoginRoute"), backStack())
    }

    private class InMemoryTermsRepository : TermsRepository {
        var saved: TermsAcceptance? = null

        override suspend fun acceptance(): TermsAcceptance? = saved

        override suspend fun saveAcceptance(acceptance: TermsAcceptance): Result<Unit> {
            saved = acceptance
            return Result.success(Unit)
        }
    }

    /** Nobody is signed in; the screens only open, so nothing else is called. */
    private object SignedOutAuthClient : AuthClient {
        override suspend fun currentUser(): AuthUser? = null
        override suspend fun signIn(email: String, password: String): SignInStep = throw NotImplementedError()
        override suspend fun submitMfaPhoneNumber(phoneNumber: String): SignInStep = throw NotImplementedError()
        override suspend fun submitMfaCode(code: String): AuthUser = throw NotImplementedError()
        override suspend fun signUp(name: String, email: String, password: String) = throw NotImplementedError()
        override suspend fun confirmSignUp(email: String, code: String) = throw NotImplementedError()
        override suspend fun resetPassword(email: String) = throw NotImplementedError()
        override suspend fun signInWithGoogle(): AuthUser = throw NotImplementedError()
        override suspend fun accessToken(scopes: List<String>): String = throw NotImplementedError()
        override suspend fun signOut() = throw NotImplementedError()
    }

    private companion object {
        const val HOME = "home"
        const val ACCEPT = "Accept"
        const val AGREE = "I have read and accept the terms and the risk notice"
        const val NOT_ADVICE = "Not investment advice"
        const val SIGN_IN = "Sign In"
    }
}
