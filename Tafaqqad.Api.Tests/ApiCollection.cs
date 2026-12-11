namespace Tafaqqad.Api.Tests;

/// One shared app and database for all test classes. Without this, xUnit would run the classes in
/// parallel and each one would drop the same database while another is using it.
[CollectionDefinition(Name)]
public class ApiCollection : ICollectionFixture<TafaqqadFactory>
{
    public const string Name = "api";
}