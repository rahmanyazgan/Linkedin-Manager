package com.rahmanyazgan.linkedinmanager.data

import android.content.Context

object Loc {
    private const val PREF_NAME = "linkedin_manager_prefs"
    private const val KEY_LANG = "lang"

    @Volatile
    var isEn: Boolean = false
        private set

    fun init(context: Context) {
        val prefs = context.getSharedPreferences(PREF_NAME, Context.MODE_PRIVATE)
        isEn = prefs.getString(KEY_LANG, "tr") == "en"
    }

    fun toggle(context: Context): Boolean {
        isEn = !isEn
        context.getSharedPreferences(PREF_NAME, Context.MODE_PRIVATE)
            .edit()
            .putString(KEY_LANG, if (isEn) "en" else "tr")
            .apply()
        return isEn
    }

    fun s(tr: String, en: String): String = if (isEn) en else tr
}
