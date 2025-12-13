package com.sovereign.emissary.sovereignemissary

import io.ktor.client.*
import io.ktor.client.call.* // <-- IMPORTANT: We now need the .body() extension
import io.ktor.client.engine.cio.*
import io.ktor.client.plugins.contentnegotiation.* // <-- The translation brain
import io.ktor.client.request.*
import io.ktor.client.statement.*
import io.ktor.serialization.kotlinx.json.* // <-- The specific dialect (Kotlinx JSON)
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import kotlinx.serialization.json.Json // <-- The JSON configuration tool
import io.ktor.util.reflect.typeInfo

// A singleton object dedicated to outbound communication. This is our "Diplomat".
object KingdomConnector {

    // --- THE UPGRADE ---
    // We are now configuring our client with a "translation brain".
    private val client = HttpClient(CIO) {
        // This 'install' block is the modern Ktor 2.x way
        install(ContentNegotiation) {
            json(Json {
                ignoreUnknownKeys = true
                isLenient = true
                // This is the key for Newtonsoft compatibility!
                // It ensures we correctly deserialize PascalCase from the server.
                // We handle this with @SerialName in our data classes, but this is a good global setting.
                // For now, our @SerialName is sufficient, but this is good to know.
            })
        }
    }

    private const val MCP_SERVER_URL = "http://localhost:5150" // This will be configurable later

    // Suspending function to handle the network call cleanly.
    // Notice the return type has been promoted from Result<String> to Result<List<ToolInfo>>.
    suspend fun listTools(): Result<List<ToolInfo>> {
        return withContext(Dispatchers.IO) { // Ensure we run on a background thread
            try {
                val response: HttpResponse = client.get("$MCP_SERVER_URL/mcp/list_tools")

                if (response.status.value in 200..299) {
                    // --- THE PROMOTION ---
                    // Instead of relying on inference, we explicitly pass the complete type info.
                    // This gives the serializer the full "List of ToolInfo" recipe at runtime.
                    val tools: List<ToolInfo> = response.body(typeInfo<List<ToolInfo>>())
                    Result.success(tools)
                } else {
                    val errorBody = response.bodyAsText()
                    Result.failure(Exception("Connection failed with status ${response.status}: $errorBody"))
                }
            } catch (e: Exception) {
                // Catches network errors like "Connection refused"
                Result.failure(Exception("Connection error: ${e.message}"))
            }
        }
    }
}