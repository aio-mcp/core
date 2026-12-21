using AIO.Sdk.Capabilities;
using AIO.Sdk.Categories;
using AIO.Sdk.Context;
using AIO.Sdk.Enrichment;
using AIO.Sdk.Files;
using AIO.Sdk.Skills;
using AIO.Sdk.Tools;

namespace AIO.Sdk;

public sealed record CategoryRegistration(TaskCategoryDescriptor Descriptor);

public sealed record CapabilityRegistration(CapabilityDescriptor Descriptor, CapabilityHandler Handler);

public sealed record FileTypeRegistration(FileTypeDescriptor Descriptor);

public sealed record FileHandlerRegistration(FileHandlerDescriptor Descriptor, FileHandler Handler);

public sealed record SkillRegistration(SkillDescriptor Descriptor);

public sealed record EnricherRegistration(EnrichmentProviderDescriptor Descriptor, EnrichmentHandler Handler);

public sealed record ContextProviderRegistration(ContextProviderDescriptor Descriptor, ContextProviderHandler Handler);

public sealed record ToolRegistration(ToolDescriptor Descriptor, ToolHandler Handler);

public sealed record ResourceRegistration(ResourceDescriptor Descriptor, ResourceHandler Handler);

/// <summary>Default <see cref="IPluginBuilder"/> implementation used by the runtime.</summary>
public sealed class PluginBuilder : IPluginBuilder
{
    public List<CategoryRegistration> Categories { get; } = [];
    public List<CapabilityRegistration> Capabilities { get; } = [];
    public List<FileTypeRegistration> FileTypes { get; } = [];
    public List<FileHandlerRegistration> FileHandlers { get; } = [];
    public List<SkillRegistration> Skills { get; } = [];
    public List<EnricherRegistration> Enrichers { get; } = [];
    public List<ContextProviderRegistration> ContextProviders { get; } = [];
    public List<ToolRegistration> Tools { get; } = [];
    public List<ResourceRegistration> Resources { get; } = [];

    public IPluginBuilder AddCategory(TaskCategoryDescriptor descriptor)
    {
        Categories.Add(new CategoryRegistration(descriptor));
        return this;
    }

    public IPluginBuilder AddCategory<T>() where T : class, ITaskCategoryProvider, new()
    {
        return AddCategory(new T().Describe());
    }

    public IPluginBuilder AddCapability(CapabilityDescriptor descriptor, CapabilityHandler handler)
    {
        Capabilities.Add(new CapabilityRegistration(descriptor, handler));
        return this;
    }

    public IPluginBuilder AddCapability<T>() where T : class, ICapability, new()
    {
        var capability = new T();
        return AddCapability(capability.Describe(), capability.ExecuteAsync);
    }

    public IPluginBuilder AddFileType(FileTypeDescriptor descriptor)
    {
        FileTypes.Add(new FileTypeRegistration(descriptor));
        return this;
    }

    public IPluginBuilder AddFileType<T>() where T : class, IFileTypeProvider, new()
    {
        return AddFileType(new T().Describe());
    }

    public IPluginBuilder AddFileHandler(FileHandlerDescriptor descriptor, FileHandler handler)
    {
        FileHandlers.Add(new FileHandlerRegistration(descriptor, handler));
        return this;
    }

    public IPluginBuilder AddFileHandler<T>() where T : class, IFileHandler, new()
    {
        var handler = new T();
        return AddFileHandler(handler.Describe(), handler.HandleAsync);
    }

    public IPluginBuilder AddSkill(SkillDescriptor descriptor)
    {
        Skills.Add(new SkillRegistration(descriptor));
        return this;
    }

    public IPluginBuilder AddSkill<T>() where T : class, ISkillProvider, new()
    {
        return AddSkill(new T().Describe());
    }

    public IPluginBuilder AddEnricher(EnrichmentProviderDescriptor descriptor, EnrichmentHandler handler)
    {
        Enrichers.Add(new EnricherRegistration(descriptor, handler));
        return this;
    }

    public IPluginBuilder AddEnricher<T>() where T : class, IEnricher, new()
    {
        var enricher = new T();
        return AddEnricher(enricher.Describe(), enricher.EnrichAsync);
    }

    public IPluginBuilder AddContextProvider(ContextProviderDescriptor descriptor, ContextProviderHandler handler)
    {
        ContextProviders.Add(new ContextProviderRegistration(descriptor, handler));
        return this;
    }

    public IPluginBuilder AddContextProvider<T>() where T : class, IContextProvider, new()
    {
        var provider = new T();
        return AddContextProvider(provider.Describe(), provider.ProvideAsync);
    }

    public IPluginBuilder AddTool(ToolDescriptor descriptor, ToolHandler handler)
    {
        Tools.Add(new ToolRegistration(descriptor, handler));
        return this;
    }

    public IPluginBuilder AddTool<T>() where T : class, IToolProvider, new()
    {
        var tool = new T();
        return AddTool(tool.Describe(), tool.CallAsync);
    }

    public IPluginBuilder AddResource(ResourceDescriptor descriptor, ResourceHandler handler)
    {
        Resources.Add(new ResourceRegistration(descriptor, handler));
        return this;
    }

    public IPluginBuilder AddResource<T>() where T : class, IResourceProvider, new()
    {
        var resource = new T();
        return AddResource(resource.Describe(), resource.ReadAsync);
    }
}
