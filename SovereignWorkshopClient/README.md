# SovereignWorkshopClient

## Project Title
Sovereign Workshop Client

## Description
This project is the frontend client for the Sovereign Workshop application, built with React and TypeScript. It provides a user interface for interacting with the Sovereign Workshop Server, enabling users to engage in chat conversations, send and receive messages in real-time, and manage attachments. The client is designed to be a minimal yet functional interface, demonstrating integration with a .NET backend via RESTful APIs and SignalR for real-time communication.

## API Interaction Updates
Following a recent architectural refactor on the backend, the client's API interactions for session management have been updated:
*   **Session Creation/Update:** Now uses `SessionRequestDto` for sending session name data.
*   **Session Retrieval:** Expects `SessionResponseDto` for comprehensive session data, including messages and attachments.
*   **Attachment Handling:** The client now sends base64 encoded attachment data directly within the `CreateMessageRequest`, which the backend processes into physical files and metadata.

## Features
*   **Real-time Chat:** Send and receive chat messages instantly.
*   **Server API Integration:** Communicates with the backend via `POST /api/Chat` for sending messages using the `CreateMessageRequest` shape.
*   **Real-time Updates:** Receives real-time message updates (MessageAdded, MessageUpdated, MessageDeleted) from the SignalR hub (`/hubs/chat`).
*   **Attachment Management:** Supports uploading attachments, which are processed and stored by the backend.
*   **Optimistic UI:** Provides a responsive user experience with optimistic rendering of user actions.
*   **Session Management:** Displays and allows selection of chat sessions, with updated API contracts for creation, retrieval, and updates.

## Technologies Used
*   **React:** A JavaScript library for building user interfaces.
*   **TypeScript:** A typed superset of JavaScript that compiles to plain JavaScript.
*   **Vite:** A fast build tool that provides an extremely fast development experience.
*   **SignalR Client:** For real-time communication with the ASP.NET Core SignalR hub.
*   **Axios (or similar):** For making HTTP requests to the backend API.
*   **Zustand (or similar):** For state management (inferred from `store/chatStore.ts`, `store/settingsStore.ts`).

## Getting Started

### Prerequisites
*   **Node.js:** Version 18+ (20+ recommended).
*   **SovereignWorkshopServer:** The backend server must be running locally and configured with CORS allowing the client's origin (e.g., `http://localhost:5173`).

### Installation
1.  **Navigate to the client directory:**
    ```bash
    cd SovereignWorkshop/SovereignWorkshopClient
    ```
2.  **Install dependencies:**
    ```bash
    npm ci
    ```

### Configuration
The client uses environment variables for configuration, primarily defined in `.env.development` (checked into the repository) and can be overridden by `.env.local` (not checked in).

**`.env.development` example:**
```
VITE_API_BASE_URL=http://localhost:5001
VITE_HUB_URL=http://localhost:5001/hubs/chat
```

*   `VITE_API_BASE_URL`: The base URL for the backend API.
*   `VITE_HUB_URL`: The URL for the SignalR chat hub.

### Running the Application
To start the development server:

```bash
npm run dev
```

Open your browser to `http://localhost:5173` (or the port indicated by Vite) to access the application. The development proxy forwards `/api` and `/hubs` requests to `VITE_API_BASE_URL`.

### Building for Production
To build the client for production:

```bash
npm run build
```

To preview the production build locally:

```bash
npm run preview
```

### Docker
To build and run the client using Docker:

1.  **Build the Docker image:**
    ```bash
    docker build -t sovereign-workshop-client .
    ```
2.  **Run the Docker container:**
    ```bash
    docker run --rm -p 8080:80 sovereign-workshop-client
    ```

Access the application in your browser at `http://localhost:8080`.

**Note:** Ensure the backend API's CORS policy allows the deployed origin of the Docker container, or serve the client behind a reverse proxy with the API.

## Project Structure Overview
*   `src/components/`: Reusable React components (e.g., `Chat.tsx`, `MessageBubble.tsx`).
*   `src/pages/`: Top-level components representing different views or pages (e.g., `MainPage.tsx`).
*   `src/services/`: Modules for interacting with the backend API and SignalR hub (e.g., `api.ts`, `hub.ts`).
*   `src/store/`: State management stores (e.g., `chatStore.ts`, `settingsStore.ts`).
*   `src/types/`: TypeScript type definitions (e.g., `chat.ts`, `mappers.ts`), now including `SessionRequestDto`, `SessionResponseDto`, and `AttachmentMetadata`.
*   `public/`: Static assets.

## Contributing
Contributions are welcome! Please refer to the contributing guidelines (to be added).

## License
This project is licensed under the MIT License (to be added).