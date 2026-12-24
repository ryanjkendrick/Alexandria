using Alexandria.Documents.Extraction;

// The extraction child comes first: it runs before anything reads a configuration, a key or a database.
if (ExtractCommand.IsSelectedBy(args))
{
    return ExtractCommand.Run(args, ExtractCommand.ProductExtractors);
}

return 0;
