
// --- Sovereign Workshop ---
global using static WorkshopLibrary.Shared.WorkshopConstants; // Workshop constants

// --- Google APIs ---
global using Google.Apis.Auth.OAuth2; // Google authentication

// === MICROSOFT =============================================================
// --- Microsoft Extensions ---
//global using Microsoft.Extensions.AI; // AI services
global using Microsoft.Extensions.DependencyInjection; // dependency injection (Engine)
global using Microsoft.Extensions.Configuration.EnvironmentVariables; // environment variables
global using Microsoft.Extensions.Logging; // logging
global using Microsoft.Extensions.Configuration; // configuration

// // --- Microsoft CodeAnalysis ---
// global using Microsoft.CodeAnalysis; // Roslyn compiler services
// global using Microsoft.CodeAnalysis.CSharp; // C# specific Roslyn services
// global using Microsoft.CodeAnalysis.Text; // SourceText and related classes
// global using Microsoft.CodeAnalysis.Diagnostics; // analyzers
// global using Microsoft.CodeAnalysis.FlowAnalysis; // control flow analysis
// global using Microsoft.CodeAnalysis.Operations; // operation analysis

// --- Microsoft Semantic Kernel ---
global using Microsoft.SemanticKernel; // Kernel and related classes
global using Microsoft.SemanticKernel.ChatCompletion; // chat completion
global using Microsoft.SemanticKernel.Plugins; // plugin-related classes
global using Microsoft.SemanticKernel.Plugins.Document; // document-related classes
global using Microsoft.SemanticKernel.TextGeneration; // text generation
global using Microsoft.SemanticKernel.Agents; // agent-related classes
global using Microsoft.SemanticKernel.Data; // data-related classes
global using Microsoft.SemanticKernel.Embeddings; // embeddings
global using Microsoft.SemanticKernel.Functions; // function-related classes
global using Microsoft.SemanticKernel.Memory; // memory-related classes
global using Microsoft.SemanticKernel.Services; // service-related classes
global using Microsoft.SemanticKernel.Text; // text-related classes
global using Microsoft.SemanticKernel.AudioToText; // audio-to-text
global using Microsoft.SemanticKernel.TextToAudio; // text-to-audio
global using Microsoft.SemanticKernel.ImageToText; // image-to-text
global using Microsoft.SemanticKernel.TextToImage; // text-to-image

// --- Third-Party Libraries ---
global using Newtonsoft.Json; // JSON serialization/deserialization
global using Newtonsoft.Json.Linq; // working with JSON objects
global using Newtonsoft.Json.Serialization; // JSON serialization settings