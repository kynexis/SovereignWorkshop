# SovereignWorkshopServer

## Project Title
Sovereign Workshop Server

## Description
This project serves as the backend for the Sovereign Workshop application, providing API endpoints and real-time communication capabilities for a chat-based interaction system. It integrates with the Gemini API for advanced AI functionalities like summarization and content generation, manages user sessions, messages, and attachments, and supports persistent storage through Entity Framework Core.

## Features
*   **Chat Management:** Handles creation, retrieval, and storage of chat messages and sessions.
*   **Real-time Communication:** Utilizes SignalR for instant message delivery and session updates.
*   **Gemini Integration:** Interfaces with the Gemini API for AI-powered features such as token counting, summarization, and context weaving.
*   **Attachment Handling:** Manages file attachments associated with messages.
*   **Session Persistence:** Stores chat sessions and messages using a relational database.
*   **API Endpoints:** Provides a RESTful API for client-side interactions.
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
*   `Repositories/`: Abstractions for data access operations.
*   `Data/`: Entity Framework Core `DbContext` and entity definitions.
*   `Migrations/`: Database migration scripts.
*   `Models/`: Data transfer objects (DTOs) and request/response models.
*   `Configuration/`: Application-specific configuration options.
*   `Utils/`: Utility classes and helper functions.
    *   `AbstractionMapper.cs`: Provides mapping functionality between `Microsoft.Extensions.AI` (MEA) abstractions and `Mscc.GenerativeAI` library models. It translates chat messages, options, and responses between these two frameworks, ensuring compatibility and proper data flow to the Gemini API.

## API Endpoints (Examples)
*   `GET /api/session`: Retrieve all chat sessions.
*   `POST /api/session`: Create a new chat session.
*   `GET /api/message/{sessionId}`: Retrieve messages for a specific session.
*   `POST /api/message`: Send a new message.
*   `POST /api/attachments/upload`: Upload a file attachment.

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