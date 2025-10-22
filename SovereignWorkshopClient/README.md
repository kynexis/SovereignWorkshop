# SovereignWorkshopClient

A minimal React + TypeScript frontend for SovereignWorkshopServer.

Features
- Send chat messages to POST /api/Chat using CreateMessageRequest shape
- Receive realtime messages from SignalR hub (/hubs/chat): MessageAdded, MessageUpdated, MessageDeleted
- Upload attachments to POST /api/Attachments and include bookmarks in chat
- Simple chat UI with optimistic user rendering

## Prerequisites
- Node.js 18+ (20+ recommended)
- SovereignWorkshopServer running locally with CORS allowing http://localhost:5173

## Quick start
```bash
# from SovereignWorkshop/SovereignWorkshopClient
npm ci
npm run dev
# open http://localhost:5173
```

The dev proxy forwards /api and /hubs to VITE_API_BASE_URL.

## Environment
- .env.development (checked in):
```
VITE_API_BASE_URL=http://localhost:5001
VITE_HUB_URL=http://localhost:5001/hubs/chat
```
- Optionally create .env.local to override.

## Build
```bash
npm run build
npm run preview
```

## Docker
```bash
# build
docker build -t sovereign-workshop-client .
# run
docker run --rm -p 8080:80 sovereign-workshop-client
# open http://localhost:8080
```

Ensure the API CORS allows the deployed origin or serve behind a reverse proxy with the API.
