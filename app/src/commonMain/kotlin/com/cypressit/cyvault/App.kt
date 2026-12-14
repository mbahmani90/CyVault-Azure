package com.cypressit.cyvault

import androidx.compose.runtime.Composable
import androidx.compose.runtime.remember
import androidx.compose.ui.Modifier
import androidx.navigation.compose.NavHost
import androidx.navigation.compose.composable
import androidx.navigation.compose.rememberNavController
import com.cypressit.cyvault.feature.vault.AddCardScreen
import com.cypressit.cyvault.feature.vault.AssistantScreen
import com.cypressit.cyvault.feature.vault.VaultHomeScreen
import com.cypressit.cyvault.navigation.AddCardRoute
import com.cypressit.cyvault.navigation.AssistantRoute
import com.cypressit.cyvault.navigation.AuthGraphRoute
import com.cypressit.cyvault.navigation.TermsNoticeRoute
import com.cypressit.cyvault.navigation.TermsRoute
import com.cypressit.cyvault.navigation.VaultHomeRoute
import com.cypressit.cyvault.navigation.authGraph
import com.cypressit.cyvault.navigation.navigateClearingBackStack
import com.cypressit.cyvault.navigation.termsDestinations
import com.cypressit.cyvault.systemdesign.components.exposeTestTags
import com.cypressit.cyvault.systemdesign.theme.CyTheme

/**
 * The app's only NavHost. Features expose plain screens that report events through
 * callbacks; every route and every navigation decision lives here and in [com.cypressit.cyvault.navigation].
 */
@Composable
fun App() {
    CyTheme {
        val navController = rememberNavController()

        NavHost(
            navController = navController,
            // The terms come first; once accepted (now or before) they make way for sign-in.
            startDestination = TermsRoute,
            // Lets the :e2e tests find screens' test tags
            modifier = Modifier.exposeTestTags(),
        ) {
            termsDestinations(navController)
            authGraph(navController)

            composable<VaultHomeRoute> {
                VaultHomeScreen(
                    onAddCardClick = { navController.navigate(AddCardRoute) },
                    onAssistantClick = { navController.navigate(AssistantRoute) },
                    onSignedOut = { navController.navigateClearingBackStack(AuthGraphRoute) },
                )
            }

            composable<AssistantRoute> { entry ->
                // The conversation lives with the home entry, so going back and reopening the
                // assistant keeps it; sign-out clears the home entry and the conversation with it.
                val homeEntry = remember(entry) { navController.getBackStackEntry<VaultHomeRoute>() }
                AssistantScreen(
                    onBack = { navController.popBackStack() },
                    onOpenTerms = { navController.navigate(TermsNoticeRoute) { launchSingleTop = true } },
                    viewModelStoreOwner = homeEntry,
                )
            }

            composable<AddCardRoute> {
                AddCardScreen(
                    onBack = { navController.popBackStack() },
                    onCardSaved = { navController.popBackStack() },
                )
            }
        }
    }
}
