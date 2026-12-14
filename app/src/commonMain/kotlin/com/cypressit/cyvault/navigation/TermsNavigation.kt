package com.cypressit.cyvault.navigation

import androidx.navigation.NavController
import androidx.navigation.NavGraphBuilder
import androidx.navigation.compose.composable
import com.cypressit.cyvault.feature.vault.TermsNoticeScreen
import com.cypressit.cyvault.feature.vault.TermsScreen

/**
 * The terms and risk notice. [TermsRoute] is the app's start: accepting (now or on an earlier launch) replaces
 * it with the sign-in flow, so Back can't return to it, and Back on it leaves the app. [TermsNoticeRoute] shows
 * the same text again, read-only, on top of whatever opened it.
 */
internal fun NavGraphBuilder.termsDestinations(navController: NavController) {
    composable<TermsRoute> {
        TermsScreen(onAccepted = { navController.navigateClearingBackStack(AuthGraphRoute) })
    }

    composable<TermsNoticeRoute> {
        TermsNoticeScreen(onBack = { navController.popBackStack() })
    }
}
