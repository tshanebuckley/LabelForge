namespace LabelForge.App.Services;

/// <summary>Shared UI state: which template the Print tab should show, and jobs for it from other programs.</summary>
public sealed class AppState
{
    private readonly AppSettings _settings;
    public AppState(AppSettings settings) => _settings = settings;

    public event Action? TemplatesChanged;
    public event Action<string>? TemplateSelected;

    /// <summary>Another program's slides or tubes were scanned: the Print tab opens labels for them.</summary>
    public event Action<LabDomain.Doc>? JobReceived;

    public void OpenJob(LabDomain.Doc job) => JobReceived?.Invoke(job);

    public string? CurrentTemplateId => _settings.LastTemplateId;

    public void SelectTemplate(string id)
    {
        _settings.LastTemplateId = id;
        TemplateSelected?.Invoke(id);
    }

    public void NotifyTemplatesChanged() => TemplatesChanged?.Invoke();
}
