using System.Collections.Generic;

namespace SovereignWorkshop.Core.Models;

public class VectorRecord
{
    public string Id { get; set; }
    public float[] Embedding { get; set; }
    public Dictionary<string, object> Metadata { get; set; }
}
