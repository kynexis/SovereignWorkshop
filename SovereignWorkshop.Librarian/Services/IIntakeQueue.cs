using System.Threading.Channels;
using SovereignWorkshop.Core.Models.Librarian;

namespace SovereignWorkshop.Librarian.Services
{
    public interface IIntakeQueue
    {
        ChannelReader<IntakeRequest> Reader { get; }
        ChannelWriter<IntakeRequest> Writer { get; }
    }

    public class IntakeQueue : IIntakeQueue
    {
        private readonly Channel<IntakeRequest> _channel;

        public IntakeQueue()
        {
            _channel = Channel.CreateUnbounded<IntakeRequest>(new UnboundedChannelOptions
            {
                SingleReader = true,
                SingleWriter = false
            });
        }

        public ChannelReader<IntakeRequest> Reader => _channel.Reader;
        public ChannelWriter<IntakeRequest> Writer => _channel.Writer;
    }
}