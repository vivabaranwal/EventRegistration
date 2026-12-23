using EventRegistration.Data;
using Microsoft.Extensions.Configuration;
using Npgsql;

namespace EventRegistration.Tests;

public class ConnectionStringResolverTests
{
    private static IConfiguration Config(params (string Key, string? Value)[] values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values.Select(v => new KeyValuePair<string, string?>(v.Key, v.Value))).Build();

    [Fact]
    public void Converts_neon_style_database_url()
    {
        var cs = ConnectionStringResolver.Resolve(Config(("DATABASE_URL",
            "postgresql://club_owner:p%40ss%3Aword@ep-cool-name-123456.ap-southeast-1.aws.neon.tech/clubdb?sslmode=require&channel_binding=require")));
        var b = new NpgsqlConnectionStringBuilder(cs);
        Assert.Equal("ep-cool-name-123456.ap-southeast-1.aws.neon.tech", b.Host);
        Assert.Equal(5432, b.Port);
        Assert.Equal("club_owner", b.Username);
        Assert.Equal("p@ss:word", b.Password);
        Assert.Equal("clubdb", b.Database);
        Assert.Equal(SslMode.Require, b.SslMode);
        Assert.Equal(ChannelBinding.Require, b.ChannelBinding);
    }

    [Fact]
    public void Keeps_explicit_port_and_forces_ssl()
    {
        var b = new NpgsqlConnectionStringBuilder(ConnectionStringResolver.FromDatabaseUrl("postgres://u:p@db.example.com:6543/app"));
        Assert.Equal(6543, b.Port);
        Assert.Equal(SslMode.Require, b.SslMode);
    }

    [Fact]
    public void Never_weakens_ssl_from_the_url()
    {
        var b = new NpgsqlConnectionStringBuilder(ConnectionStringResolver.FromDatabaseUrl("postgres://u:p@db.example.com/app?sslmode=disable"));
        Assert.Equal(SslMode.Require, b.SslMode);
    }

    [Fact]
    public void DefaultConnection_wins_over_DATABASE_URL()
    {
        var cs = ConnectionStringResolver.Resolve(Config(
            ("ConnectionStrings:DefaultConnection", "Host=primary;Database=a;Username=u;Password=p"),
            ("DATABASE_URL", "postgres://u:p@secondary/b")));
        Assert.Equal("primary", new NpgsqlConnectionStringBuilder(cs).Host);
    }

    [Fact]
    public void DefaultConnection_may_itself_be_a_url()
    {
        var cs = ConnectionStringResolver.Resolve(Config(("ConnectionStrings:DefaultConnection", "postgres://u:p@host.example.com/db")));
        Assert.Equal("host.example.com", new NpgsqlConnectionStringBuilder(cs).Host);
    }

    [Fact]
    public void Returns_null_when_nothing_is_set()
    {
        Assert.Null(ConnectionStringResolver.Resolve(Config()));
        Assert.Null(ConnectionStringResolver.Resolve(Config(("DATABASE_URL", "  "))));
    }

    [Theory]
    [InlineData("mysql://u:p@host/db")]
    [InlineData("postgres://")]
    public void Rejects_bad_urls(string url) =>
        Assert.ThrowsAny<FormatException>(() => ConnectionStringResolver.FromDatabaseUrl(url));

    [Fact]
    public void Search_pattern_escapes_like_wildcards()
    {
        Assert.Equal(string.Empty, PostgresEventRepository.ToLikePattern("  "));
        Assert.Equal("%50\\%\\_off\\\\%", PostgresEventRepository.ToLikePattern("50%_off\\"));
    }
}
