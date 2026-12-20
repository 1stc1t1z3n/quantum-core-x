using AwesomeAssertions;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using QuantumCore.API;
using QuantumCore.Game.Shops;

namespace Game.Tests;

public class TsvShopProviderTests
{
    private readonly IFileProvider _fileProvider = Substitute.For<IFileProvider>();
    private readonly TsvShopProvider _provider;

    public TsvShopProviderTests()
    {
        _provider = new TsvShopProvider(_fileProvider, NullLogger<TsvShopProvider>.Instance);
    }

    [Fact]
    public async Task Load()
    {
        _fileProvider.GetFileInfo("shops.tsv").Returns(_ =>
        {
            var fileInfo = Substitute.For<IFileInfo>();
            fileInfo.Exists.Returns(true);
            fileInfo.CreateReadStream().Returns(new MemoryStream([
                .. """
                   vnum	name	npc_vnum
                   1	Weapon Shop Dealer	9001
                   """u8
            ]));
            return fileInfo;
        });
        _fileProvider.GetFileInfo("shop_items.tsv").Returns(_ =>
        {
            var fileInfo = Substitute.For<IFileInfo>();
            fileInfo.Exists.Returns(true);
            fileInfo.CreateReadStream().Returns(new MemoryStream([
                .. """
                   shop_vnum	item_vnum	count
                   1	20	1
                   """u8
            ]));
            return fileInfo;
        });

        // S1-54: no leftover 10 s delay on startup
        await _provider.LoadAsync(TestContext.Current.CancellationToken)
            .WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        _provider.Shops.Should().BeEquivalentTo([
            new ShopMonsterInfo(9001, [
                new ShopItemInfo(20)
            ])
        ]);
    }

    // S1-54: missing shop files are a valid setup: empty shops and a warning without exception, no throw
    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task Load_MissingFiles_WarnsAndLoadsNoShopsAsync(bool shopsExist, bool shopItemsExist)
    {
        var logger = new ListLogger();
        var provider = new TsvShopProvider(_fileProvider, logger);
        var shops = Substitute.For<IFileInfo>();
        shops.Exists.Returns(shopsExist);
        var shopItems = Substitute.For<IFileInfo>();
        shopItems.Exists.Returns(shopItemsExist);
        _fileProvider.GetFileInfo("shops.tsv").Returns(shops);
        _fileProvider.GetFileInfo("shop_items.tsv").Returns(shopItems);

        await provider.LoadAsync(TestContext.Current.CancellationToken);

        provider.Shops.Should().BeEmpty();
        logger.Entries.Should().ContainSingle().Which.Should().Be((LogLevel.Warning, (Exception?)null));
    }

    // TsvShopProvider is internal, so NSubstitute cannot proxy ILogger<TsvShopProvider>
    private sealed class ListLogger : ILogger<TsvShopProvider>
    {
        public List<(LogLevel Level, Exception? Exception)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Entries.Add((logLevel, exception));
    }
}
