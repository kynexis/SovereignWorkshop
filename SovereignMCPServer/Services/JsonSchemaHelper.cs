using Newtonsoft.Json.Schema;
using Newtonsoft.Json.Schema.Generation;

namespace SovereignMCPServer.Services;

public static class JsonSchemaHelper
{
    public static JSchema GenerateSchema(Type argType)
    {
        // Use the powerful, built-in generator from the library.
        var generator = new JSchemaGenerator();
        return generator.Generate(argType);
    }
}