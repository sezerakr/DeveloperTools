using Xunit;

namespace DeveloperTools.Tests;

/// <summary>Tests that swap the static AppServices.Storage run one at a time.</summary>
[CollectionDefinition("AppServices", DisableParallelization = true)]
public class AppServicesCollection;
