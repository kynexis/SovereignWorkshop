package com.sovereign.emissary.sovereignemissary

import com.intellij.openapi.application.ApplicationManager
import com.intellij.ui.components.JBLabel
import com.intellij.ui.components.JBPanel
import com.intellij.util.concurrency.AppExecutorUtil
import com.intellij.util.ui.JBUI
import javax.swing.Box
import javax.swing.BoxLayout
import javax.swing.JButton

class EmissaryToolWindowPanel : JBPanel<EmissaryToolWindowPanel>() {
    init {
        layout = BoxLayout(this, BoxLayout.Y_AXIS)
        border = JBUI.Borders.empty(10)

        // --- Status Section ---
        val statusLabel = JBLabel("Status: Disconnected")
        statusLabel.alignmentX = JBLabel.LEFT_ALIGNMENT

        // --- Control Section ---
        val connectButton = JButton("Connect to Kingdom")
        connectButton.alignmentX = JButton.LEFT_ALIGNMENT

        connectButton.addActionListener {
            statusLabel.text = "Status: Connecting..."

            val backgroundExecutor = AppExecutorUtil.getAppExecutorService()

            backgroundExecutor.submit {
                val result = try {
                    // THIS IS THE FIX: The function already returns a Result. Just use it directly.
                    kotlinx.coroutines.runBlocking {
                        KingdomConnector.listTools()
                    }
                } catch (e: Exception) {
                    Result.failure(e)
                }

                ApplicationManager.getApplication().invokeLater {
                    result.onSuccess { tools -> // The parameter is no longer a String, it's a List<ToolInfo>!
                        statusLabel.text = "Status: Connected. Tools found: ${tools.size}"

                        // We now have structured data! We can iterate and access properties.
                        println("Success! The Emissary has returned with a list of available tools:")
                        tools.forEach { tool ->
                            println("  - Name: ${tool.name}")
                            println("    Description: ${tool.description}")
                            println("    Input Schema: Requires properties -> ${tool.inputSchema.required.joinToString()}")
                            println("    -----------")
                        }
                    }.onFailure { errorMessage -> // The failure case remains the same
                        statusLabel.text = "Status: Connection Failed"
                        println(errorMessage)
                    }
                }
            }
        } // The ActionListener lambda now correctly ends here.

        // --- THE FIX ---
        // This block has been moved outside the ActionListener.
        // It now executes immediately when the panel is initialized.
        add(statusLabel)
        add(Box.createVerticalStrut(10))
        add(connectButton)
        add(Box.createVerticalGlue())
    }
}