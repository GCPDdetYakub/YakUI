namespace YakUI.Core.Install;

/// <summary>
/// Ход установки, обновления и «Обновить всё» по пакету (FR-84a): скачивание в процентах, затем «Проверка» и «Установка».
/// Реализация в окне показывает его полосой в строке пакета и в карточке.
/// </summary>
public interface IInstallProgress
{
    /// <summary>Начать операцию над пакетом; <paramref name="ct"/> — отмена всей операции.</summary>
    IInstallProgressScope Begin(string package, CancellationToken ct);
}

public interface IInstallProgressScope : IDisposable
{
    /// <summary>Отмена скачивания: кнопка «Отмена» в строке или отмена всей операции.</summary>
    CancellationToken DownloadToken { get; }

    void Downloading(long done, long? total);

    /// <summary>Проверка скачанного файла (ZIP, SHA-256).</summary>
    void Verifying();

    void Installing();

    void Succeeded();

    void Failed(string message);
}

public static class InstallProgressExtensions
{
    /// <summary>Отчёт загрузчика → этапы «Скачивание» / «Проверка».</summary>
    public static IProgress<Downloads.DownloadProgress> AsDownloadProgress(this IInstallProgressScope scope) =>
        new Reporter(scope);

    private sealed class Reporter(IInstallProgressScope scope) : IProgress<Downloads.DownloadProgress>
    {
        public void Report(Downloads.DownloadProgress value)
        {
            if (value.Verifying)
                scope.Verifying();
            else
                scope.Downloading(value.Done, value.Total);
        }
    }
}
