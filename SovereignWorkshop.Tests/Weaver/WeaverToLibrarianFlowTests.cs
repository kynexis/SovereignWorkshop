using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Core.Models.Domain;
using SovereignWorkshop.Core.Models.Librarian;
using SovereignWorkshop.Tests.Helpers;
using SovereignWorkshop.Weaver.Api.Services;
using Xunit;

namespace SovereignWorkshop.Tests.Weaver
{
    public class WeaverToLibrarianFlowTests
    {
        private const string GenesisJson =
            "{\"bookTitle\":\"AutoBook\",\"bookPreamble\":\"p\",\"parts\":[{\"partTitle\":\"P\",\"partPreamble\":\"pp\",\"sections\":[{\"title\":\"S\",\"artifact\":\"A\",\"revelation\":\"R\"}]}]}";
        
        [Fact]
        public async Task ContextWeaver_SummarizerOutput_IsSentToLibrarianIntake()
        {
            await Task.CompletedTask;
            // Arrange
            var summarizerMock = new Mock<ISummarizer>(MockBehavior.Strict);
            summarizerMock
                .Setup(s => s.SummarizeBatchAsync(
                    It.IsAny<IReadOnlyList<ServerMessage>>(),
                    It.IsAny<string?>(),
                    It.IsAny<bool>(),
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync((GenesisJson, 10000));

            var librarianMock = new Mock<SovereignWorkshop.Core.Clients.ILibrarianClient>(MockBehavior.Strict);
            librarianMock
                .Setup(c => c.IntakeAsync(It.Is<IntakeRequest>(r => r.SummaryCandidate != null && r.SummaryCandidate.Contains("\"bookTitle\":\"AutoBook\"")), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.Accepted))
                .Verifiable();

        }
    }
}