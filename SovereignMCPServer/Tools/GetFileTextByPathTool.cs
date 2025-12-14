using SovereignMCPServer.Models;
﻿using Newtonsoft.Json;
﻿using SovereignMCPServer.Clients; // Added
﻿
﻿namespace SovereignMCPServer.Tools;
﻿
﻿// The arguments record is correct as a top-level type in the namespace.
﻿public record GetFileTextByPathArgs(
﻿    [property: JsonProperty("path_in_project")] string PathInProject
﻿);
﻿
﻿public class GetFileTextByPathTool : IMcpTool
﻿{
﻿    public string Name => "get_file_text_by_path";
﻿    public string Description => "Retrieves the text content of a file using its path relative to the project root, proxied via SovereignEmissary.";
﻿    public Type ArgType => typeof(GetFileTextByPathArgs);
﻿
﻿    private readonly ISovereignEmissaryClient _emissaryClient; // Added
﻿
﻿    public GetFileTextByPathTool(ISovereignEmissaryClient emissaryClient) // Added constructor
﻿    {
﻿        _emissaryClient = emissaryClient;
﻿    }
﻿    
﻿    public async Task<object> ExecuteAsync(object args)
﻿    {
﻿        var toolArgs = (GetFileTextByPathArgs)args;
﻿        
﻿        try
﻿        {
﻿            // Use the Emissary client to read the file
﻿            var fileContent = await _emissaryClient.ReadFileAsync(toolArgs.PathInProject);
﻿            
﻿            return new ToolResponse(Result: fileContent);
﻿        }
﻿        catch (Exception ex)
﻿        {
﻿            return new ToolResponse(Error: $"Failed to read file via Emissary: {ex.Message}");
﻿        }
﻿    }
﻿}
﻿