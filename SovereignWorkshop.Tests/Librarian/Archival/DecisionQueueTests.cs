using System.Threading.Tasks;
using SovereignWorkshop.Core.Models.Librarian;
using SovereignWorkshop.Librarian.Services;
using Xunit;
using SovereignWorkshop.Librarian.Services;
using Xunit;

namespace SovereignWorkshop.Tests.Librarian.Archival
{
    public class DecisionQueueTests
    {
        [Fact]
        public async Task DecisionQueue_BoundedWriterReader_WritesAndReads()
        {
            var queue = new DecisionQueue(capacity: 2);
            var req1 = new DecisionRequest(System.Guid.NewGuid(), "ctx1", "col");
            var req2 = new DecisionRequest(System.Guid.NewGuid(), "ctx2", "col");

            await queue.Writer.WriteAsync(req1);
            await queue.Writer.WriteAsync(req2);

            var read1 = await queue.Reader.ReadAsync();
            var read2 = await queue.Reader.ReadAsync();

            Assert.Equal(req1.RevelationItemId, read1.RevelationItemId);
            Assert.Equal(req2.RevelationItemId, read2.RevelationItemId);
        }
    }
}