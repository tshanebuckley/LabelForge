namespace LabelForge.App.Services;

/// <summary>Shared UI state: which template the Print tab should show.</summary>
public sealed class AppState
{
    private readonly AppSettings _settings;
    public AppState(AppSettings settings) => _settings = settings;

    public event Action? TemplatesChanged;
    public event Action<string>? TemplateSelected;

    public string? CurrentTemplateId => _settings.LastTemplateId;

    public void SelectTemplate(string id)
    {
        _settings.LastTemplateId = id;
        TemplateSelected?.Invoke(id);
    }

    public void NotifyTemplatesChanged() => TemplatesChanged?.Invoke();
}
