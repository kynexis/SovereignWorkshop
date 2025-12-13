package com.sovereign.emissary.sovereignemissary

import kotlinx.serialization.SerialName
import kotlinx.serialization.Serializable

// This is the top-level contract for a single tool.
// We use @SerialName to map the PascalCase JSON keys to idiomatic Kotlin camelCase properties.
@Serializable
data class ToolInfo(
    @SerialName("name") val name: String, // Change from "Name" to "name" if needed
    @SerialName("description") val description: String,
    @SerialName("inputSchema") val inputSchema: InputSchema, // Example of a different field name
)

// This defines the structure of the tool's expected input.
@Serializable
data class InputSchema(
    @SerialName("type") val type: String, // e.g., "object"
    @SerialName("properties") val properties: Map<String, PropertySchema> = emptyMap(),
    @SerialName("required") val required: List<String> = emptyList()
)

// This describes a single property within the input schema.
// Note that "type" is a List<String> to correctly handle cases like ["string", "null"]
// which our C# server generates for nullable strings.
@Serializable
data class PropertySchema(
    @SerialName("type") val type: List<String>
)