package com.sovereign.emissary.sovereignemissary

import com.intellij.openapi.actionSystem.ActionUpdateThread
import com.intellij.openapi.actionSystem.AnActionEvent
import com.intellij.openapi.project.DumbAwareAction
import com.intellij.openapi.ui.Messages // <-- The wizard may not have added this, make sure it's here!

internal class HelloWorldAction : DumbAwareAction() {
    override fun getActionUpdateThread(): ActionUpdateThread = ActionUpdateThread.BGT

    override fun update(e: AnActionEvent) {
        // We can leave this empty for now. The action will always be enabled.
    }

    override fun actionPerformed(e: AnActionEvent) {
        // This is the code that runs when our button is clicked.
        Messages.showInfoMessage(
            "The SovereignEmissary is online. The foundation is laid.",
            "A Proclamation"
        )
    }
}