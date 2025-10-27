
// --- Sovereign Workshop ---

// --- Workshop Library ---
global using static SovereignWorkshopServer.WorkshopConstants; // Workshop constants

// --- System ---
global using System; // base types
global using System.Collections.Generic; // collections
global using System.Linq; // LINQ
global using System.Threading.Tasks; // async
global using System.Text; // string encoding
global using System.IO; // file I/O
global using System.Net.Http; // HTTP client
global using System.Net.Http.Json; // JSON serialization/deserialization
global using System.Threading; // threading
global using System.Reflection; // reflection
global using System.Diagnostics; // debugging
global using System.Text.RegularExpressions; // regular expressions
global using System.ComponentModel.DataAnnotations; // data annotations
global using System.ComponentModel.DataAnnotations.Schema; // data annotations
global using System.Runtime.CompilerServices; // compiler-generated code attributes
global using System.Runtime.Serialization; // serialization
global using System.Runtime.Serialization.Formatters.Binary; // binary serialization
global using System.Runtime.Serialization.Json; // JSON serialization

// --- ASP.NET ---
global using Microsoft.AspNetCore.Mvc; // MVC
global using Microsoft.AspNetCore.Mvc.Formatters; // formatters
global using Microsoft.AspNetCore.Mvc.ModelBinding; // model binding
global using Microsoft.AspNetCore.Mvc.ModelBinding.Metadata; // model binding metadata
global using Microsoft.AspNetCore.Mvc.ModelBinding.Validation; // model binding validation
global using Microsoft.AspNetCore.SignalR; // SignalR
global using Microsoft.AspNetCore.Authorization; // Authorization
global using Microsoft.AspNetCore.Http; // HTTP

// --- Polly (Policies) ---
global using Polly; // Polly
global using Polly.Bulkhead; // Bulkhead
global using Polly.CircuitBreaker; // Circuit Breaker
global using Polly.Timeout; // Timeout
global using Polly.Retry; // Retry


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
global using Microsoft.CodeAnalysis; // Roslyn compiler services
global using Microsoft.CodeAnalysis.CSharp; // C# specific Roslyn services
global using Microsoft.CodeAnalysis.Text; // SourceText and related classes
global using Microsoft.CodeAnalysis.Diagnostics; // analyzers
global using Microsoft.CodeAnalysis.FlowAnalysis; // control flow analysis
global using Microsoft.CodeAnalysis.Operations; // operation analysis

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
// global using Newtonsoft.Json; // JSON serialization/deserialization
// global using Newtonsoft.Json.Linq; // working with JSON objects
// global using Newtonsoft.Json.Serialization; // JSON serialization settings