using System.Runtime.CompilerServices;

// Optional first-party integration shares the editor's file validation, not a public runtime API.
[assembly: InternalsVisibleTo("SimplyLocalize.SpineIntegration.Editor")]
[assembly: InternalsVisibleTo("SimplyLocalize.Tests.EditMode")]
[assembly: InternalsVisibleTo("SimplyLocalize.Addressables.Editor")]
[assembly: InternalsVisibleTo("SimplyLocalize.Addressables.Tests")]
