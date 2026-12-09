package com.cypressit.cyvault.testtags

object VaultHomeTags {
    const val ASSISTANT_BUTTON = "vault_home_assistant_button"
    const val MENU_BUTTON = "vault_home_menu_button"
    const val DRAWER_CARDS_ITEM = "vault_home_drawer_cards_item"
    const val ADD_ITEM_BUTTON = "vault_home_add_item_button"
    const val TRANSFER_BUTTON = "vault_home_transfer_button"
    const val TOTAL_LOADING = "vault_home_total_loading"
    const val BALANCE_LIST = "vault_home_balance_list"
    const val BALANCES_EMPTY_TEXT = "vault_home_balances_empty_text"
    const val BALANCES_LOAD_FAILED_TEXT = "vault_home_balances_load_failed_text"
    const val BALANCES_RETRY_BUTTON = "vault_home_balances_retry_button"

    // Every balance row has the same tag; tests tell rows apart by their text.
    const val BALANCE_ROW = "vault_home_balance_row"

    // The top bar in selection mode
    const val SELECTION_COUNT_TEXT = "vault_home_selection_count_text"
    const val SELECTION_CLOSE_BUTTON = "vault_home_selection_close_button"
    const val SELECTION_SELECT_ALL_BUTTON = "vault_home_selection_select_all_button"
    const val SELECTION_DELETE_BUTTON = "vault_home_selection_delete_button"
}
