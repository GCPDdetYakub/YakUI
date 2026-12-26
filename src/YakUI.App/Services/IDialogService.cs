namespace YakUI.App.Services;

/// <summary>Подтверждения перед необратимыми действиями (FR-85).</summary>
public interface IDialogService
{
    Task<bool> ConfirmAsync(string title, string message, string confirmText);

    /// <summary>
    /// Сообщение с несколькими действиями (FR-44: «Открыть папку», «Копировать путь»); индекс нажатой кнопки или -1 —
    /// окно закрыто. Действия не закрывают окно, если <paramref name="keepOpen"/> для кнопки вернул true.
    /// <paramref name="closeButton"/> — false: без кнопки «Закрыть», если отказ уже есть среди действий (остаются «✕» и Esc).
    /// </summary>
    Task<int> ChooseAsync(string title, string message, IReadOnlyList<string> buttons, Func<int, bool>? keepOpen = null, bool closeButton = true) =>
        ConfirmAsync(title, message, buttons[0]).ContinueWith(t => t.Result ? 0 : -1, TaskScheduler.Default);

    /// <summary>
    /// 0.4.16 (п. 6): подтверждение с группами путей («Папка: …», «Объекты: 14 файлов в …») и полным списком файлов по
    /// кнопке «Показать файлы». Пути — Plex Mono 12, перенос только по «\».
    /// </summary>
    Task<bool> ConfirmFilesAsync(string title, string message, IReadOnlyList<string> groups, IReadOnlyList<string> files, string confirmText) =>
        ConfirmAsync(title, message + Environment.NewLine + string.Join(Environment.NewLine, groups), confirmText);

    /// <summary>0.4.16: выбор из списка («Привязать к плагину…»); индекс или -1 — отмена.</summary>
    Task<int> PickAsync(string title, string message, IReadOnlyList<string> items, string confirmText) =>
        Task.FromResult(-1);
}

/// <summary>Для тестов: заранее заданный ответ, запоминает вопросы.</summary>
public sealed class FixedDialogService(bool answer) : IDialogService
{
    public List<string> Asked { get; } = [];

    public Task<bool> ConfirmAsync(string title, string message, string confirmText)
    {
        Asked.Add(message);
        return Task.FromResult(answer);
    }

    /// <summary>Какие кнопки «нажимать» в <see cref="ChooseAsync"/> по порядку; пусто — закрыть окно.</summary>
    public Queue<int> Choices { get; } = new();

    /// <summary>Группы путей последнего <see cref="ConfirmFilesAsync"/>.</summary>
    public List<string> Groups { get; } = [];

    public Task<bool> ConfirmFilesAsync(string title, string message, IReadOnlyList<string> groups, IReadOnlyList<string> files, string confirmText)
    {
        Asked.Add(message);
        Titles.Add(title);
        Groups.Clear();
        Groups.AddRange(groups);
        return Task.FromResult(answer);
    }

    /// <summary>Заголовки окон по порядку.</summary>
    public List<string> Titles { get; } = [];

    /// <summary>Ответ на <see cref="PickAsync"/>.</summary>
    public int Pick { get; set; } = -1;

    public Task<int> PickAsync(string title, string message, IReadOnlyList<string> items, string confirmText) => Task.FromResult(Pick);

    /// <summary>Подписи кнопок последнего <see cref="ChooseAsync"/>; <see cref="HadCloseButton"/> — была ли ещё «Закрыть».</summary>
    public IReadOnlyList<string> Buttons { get; private set; } = [];

    public bool HadCloseButton { get; private set; }

    public Task<int> ChooseAsync(string title, string message, IReadOnlyList<string> buttons, Func<int, bool>? keepOpen = null, bool closeButton = true)
    {
        (Buttons, HadCloseButton) = (buttons, closeButton);
        Asked.Add(message);
        while (Choices.TryDequeue(out var c))
        {
            if (keepOpen?.Invoke(c) != true)
                return Task.FromResult(c);
        }

        return Task.FromResult(-1);
    }
}
