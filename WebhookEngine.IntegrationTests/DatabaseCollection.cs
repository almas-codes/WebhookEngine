namespace WebhookEngine.IntegrationTests;

// every database-backed test class shares one factory: each factory drops and recreates the test database,
// so running them in parallel would race on it
[CollectionDefinition("Database")]
public sealed class DatabaseCollection : ICollectionFixture<CustomWebApplicationFactory>
{
}
