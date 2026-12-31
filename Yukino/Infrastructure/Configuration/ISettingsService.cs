namespace Yukino.Infrastructure.Configuration;

public interface ISettingsService
{
    AppSettings Load();
    void Save(AppSettings settings);
}
