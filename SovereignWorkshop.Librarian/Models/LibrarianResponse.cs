// using System.Text.Json.Serialization;
//
// namespace SovereignWorkshop.Librarian.Models;
//
// public class LibrarianResponse
// {
//     [JsonPropertyName("thought_process")]
//     public string ThoughtProcess { get; set; }
//
//     [JsonPropertyName("decision_output")]
//     public DecisionData DecisionOutput { get; set; }
// }
//
// public class DecisionData
// {
//     [JsonPropertyName("decision")]
//     [JsonConverter(typeof(JsonStringEnumConverter))] // Or a custom mapper
//     public ArchivalAction Decision { get; set; }
//
//     [JsonPropertyName("reasoning")]
//     public string Reasoning { get; set; }
// }

/* TODO: Fix archival decision being persisted to relational database.
         This will require switching to llama-server from ollama (Phase 3)
         Introduce grammar.gbnf file for llama-server.
 */