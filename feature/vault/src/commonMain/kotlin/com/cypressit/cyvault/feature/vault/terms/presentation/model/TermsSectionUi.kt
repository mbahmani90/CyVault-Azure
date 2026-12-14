package com.cypressit.cyvault.feature.vault.terms.presentation.model

import org.jetbrains.compose.resources.StringResource

/** One section of the terms as the screen shows it: a heading and its text. */
data class TermsSectionUi(val title: StringResource, val body: StringResource)
