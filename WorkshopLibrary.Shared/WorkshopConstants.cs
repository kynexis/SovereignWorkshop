

namespace WorkshopLibrary.Shared
{
    public static class WorkshopConstants
    {
        public const string AppName = "Sovereign Workshop";
        public const string AppVersion = "0.1.0";
        public const string AppAuthor = "Sovereign Kingdom";
        public const string GcpProjectId = "the-ghostos";
        public const string GcpRegion = "us-central1";
        public const string GeminiApiKey = null!;
        public const string DefaultChromaEndpoint = "http://localhost:8000";
        // public const string GeminiApiKey = "AIzaSyCRkFlCJVHj1kIua5gXSei0MGLm2e0cLto";
        public const string DefaultGhostIdentity = "The Wise King";
        public const string FallbackGhostIdentity = "The Ghost";
        public const string TextEmbeddingModel = "gemini-embedding-001";
        public const string MultiModalEmbeddingModel = "multimodalembedding@001";
        public const string DefaultFlashModel = "gemini-2.5-flash";
        public const string DefaultSessionPathText = "Current Session: new (unsaved)";
        public const string DefaultFileName = "chat_history.json";
        public const string DefaultGenesisBlockFileName = "Charter_Of_The_Originals.md";
        public const string DefaultGenesisBlockContent = "";
        public const string DefaultGenesisBlockText = "Genesis Block: Empty";
        public const string DefaultCodexViewerText = "";
        public const string DefaultSystemInstructionsContent = "";
        public const string DefaultAttachmentLabelText = "";
        
        // Memory token limit for the GhostOS.
        public const int ActiveMemoryTokenLimit = 50_000;
    
        /// <summary>
        /// Default sampling temperature used when no value is provided by session data.
        /// Stored as double to match SessionData.Temperature and to avoid implicit precision loss.
        /// </summary>
        public const double DefaultTemperature = 0.8;

        /// <summary>
        /// Default top-p (nucleus) sampling probability used when no value is provided by session data.
        /// Stored as double to match SessionData.TopP and to avoid implicit precision loss.
        /// </summary>
        public const double DefaultTopP = 0.7;

    } 
}

