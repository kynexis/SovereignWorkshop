# SovereignWorkshopServer

## Project Title
Sovereign Workshop Server

## Description
This project serves as the backend for the Sovereign Workshop application, providing API endpoints and real-time communication capabilities for a chat-based interaction system. It integrates with the Gemini API for advanced AI functionalities like summarization and content generation, manages user sessions, messages, and attachments, and supports persistent storage through Entity Framework Core.

## Architectural Refinement
The project recently underwent a significant architectural refactor to enhance clarity, maintainability, and separation of concerns. Key improvements include:
*   **Clearer DTO Separation:** Distinct Data Transfer Objects (DTOs) are now used for API contracts (`Models` namespace) and internal repository operations (`Repositories` namespace).
*   **Renamed Internal DTOs:** The internal session data DTO has been renamed from `SessionDataDto` to `SessionInternalDto` to explicitly denote its use within the repository layer.
*   **Dedicated API DTOs:** New `SessionRequestDto` and `SessionResponseDto` in the `Models` namespace provide well-defined contracts for client-server communication regarding sessions.

## Features
*   **Chat Management:** Handles creation, retrieval, and storage of chat messages and sessions.
*   **Real-time Communication:** Utilizes SignalR for instant message delivery and session updates.
*   **Gemini Integration:** Interfaces with the Gemini API for AI-powered features suchs as token counting, summarization, and context weaving.
*   **Attachment Handling:** Manages file attachments associated with messages, including physical file storage and database metadata.
*   **Session Persistence:** Stores chat sessions and messages using a relational database with cascading deletes for proper cleanup.
*   **API Endpoints:** Provides a RESTful API for client-side interactions with clear request/response models.
*   **Background Workers:** Includes workers for tasks like session persistence.

## Technologies Used
*   **.NET (C#):** Core framework for building the server application.
*   **ASP.NET Core:** For building web APIs and SignalR hubs.
*   **Entity Framework Core:** ORM for database interactions and migrations.
*   **SignalR:** For real-time, bidirectional communication between server and client.
*   **Gemini API:** For AI capabilities (e.g., chat, summarization, embeddings).
*   **SQLite (or other relational database):** Default database provider, configurable via `appsettings.json`.

## Getting Started

### Prerequisites
*   .NET SDK (version compatible with the project, likely .NET 8.0)
*   A database system (e.g., SQLite, SQL Server, PostgreSQL) compatible with Entity Framework Core.
*   An API key for the Gemini API, configured in `appsettings.json` or environment variables.

### Installation
1.  **Clone the repository:**
    ```bash
    git clone <repository-url>
    cd SovereignWorkshop/SovereignWorkshopServer
    ```
2.  **Restore dependencies:**
    ```bash
    dotnet restore
    ```
3.  **Apply database migrations:**
    ```bash
    dotnet ef database update
    ```

### Configuration
Edit the `appsettings.json` file to configure database connection strings, Gemini API keys, and other application settings. Ensure your Gemini API key is securely stored and accessed.

```json
{
  "ConnectionStrings": {
    "DefaultConnection": "Data Source=SovereignWorkshop.db"
  },
  "Gemini": {
    "ApiKey": "YOUR_GEMINI_API_KEY",
    "ModelName": "gemini-pro"
  },
  "AttachmentOptions": {
    "UploadDirectory": "uploads",
    "MaxFileSizeMb": 10
  },
  "Logging": {
    "LogLevel": {
      "Default": "Information",
      "Microsoft.AspNetCore": "Warning"
    }
  },
  "AllowedHosts": "*"
}
```

### Running the Application
To run the server locally:

```bash
dotnet run
```

The server will typically start on `https://localhost:7001` and `http://localhost:5001` (or other ports specified in `Properties/launchSettings.json`).

## Project Structure Overview
*   `Controllers/`: Handles incoming HTTP requests and defines API endpoints.
*   `Hubs/`: Contains SignalR hubs for real-time communication.
*   `Services/`: Business logic and integration with external services (e.g., Gemini).
*   `Repositories/`: Abstractions for data access operations, utilizing internal DTOs like `SessionInternalDto`.
*   `Data/`: Entity Framework Core `DbContext` and entity definitions.
*   `Migrations/`: Database migration scripts.
*   `Models/`: API-facing Data Transfer Objects (DTOs) and request/response models, including `SessionRequestDto` and `SessionResponseDto`.
*   `Configuration/`: Application-specific configuration options.
*   `Utils/`: Utility classes and helper functions.
    *   `AbstractionMapper.cs`: Provides mapping functionality between `Microsoft.Extensions.AI` (MEA) abstractions and `Mscc.GenerativeAI` library models. It translates chat messages, options, and responses between these two frameworks, ensuring compatibility and proper data flow to the Gemini API.

## API Endpoints (Examples)
*   `GET /api/Sessions`: Retrieve all chat sessions, returning a list of `SessionResponseDto`.
*   `GET /api/Sessions/{id}`: Retrieve a specific chat session by ID, returning `SessionResponseDto`.
*   `POST /api/Sessions`: Create a new chat session,
    *   **Request Body:** `SessionRequestDto` (e.g., `{"name": "My New Session"}`)
    *   **Response:** `SessionResponseDto` of the newly created session.
*   `PUT /api/Sessions/{id}`: Update session metadata (e.g., name).
    *   **Request Body:** `SessionRequestDto` (e.g., `{"name": "Updated Session Name"}`)
    *   **Response:** `204 No Content` on success.
*   `DELETE /api/Sessions/{id}`: Delete a session and all its associated messages, message parts, and attachments (both database records and physical files).
*   `POST /api/Chat`: Send a message to the AI and persist it.
    *   **Request Body:** `CreateMessageRequest` (includes message content, client ID, and session ID).
    *   **Response:** `reply` (AI text), `sessionId`, `clientMessageId` (echoed).
*   `POST /api/Sessions/{id}/messages`: Append messages to an existing session.
*   `POST /api/Attachments/upload`: Upload a file attachment.

## Database Migrations
To create new migrations or update the database schema, use the Entity Framework Core CLI tools:

*   **Add a new migration:**
    ```bash
    dotnet ef migrations add [MigrationName]
    ```
*   **Update the database:**
    ```bash
    dotnet ef database update
    ```

## Contributing
Contributions are welcome! Please refer to the contributing guidelines (to be added).

## License
This project is licensed under the MIT License (to be added).