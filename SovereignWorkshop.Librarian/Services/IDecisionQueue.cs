using System;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using SovereignWorkshop.Core.Models.Librarian;

namespace SovereignWorkshop.Librarian.Services
{
    public interface IDecisionQueue
    {
        ChannelWriter<DecisionRequest> Writer { get; }
        ChannelReader<DecisionRequest> Reader { get; }
    }

    public class DecisionQueue : IDecisionQueue
    {
        private readonly Channel<DecisionRequest> _channel;

        public DecisionQueue(int capacity = 1000)
        {
            // Bounded channel to avoid unbounded memory use; adjust capacity via constructor.
            var options = new BoundedChannelOptions(capacity)
            {
                SingleReader = true,
                SingleWriter = false,
                FullMode = BoundedChannelFullMode.Wait
            };
            _channel = Channel.CreateBounded<DecisionRequest>(options);
        }

        public ChannelWriter<DecisionRequest> Writer => _channel.Writer;
        public ChannelReader<DecisionRequest> Reader => _channel.Reader;
    }
}