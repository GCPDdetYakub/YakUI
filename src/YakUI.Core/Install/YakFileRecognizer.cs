using System.Security.Cryptography;
using YakUI.Core.Catalog;
using YakUI.Core.Compat;

namespace YakUI.Core.Install;

/// <summary>Как распознан <c>.yak</c> пакета каталога (FR-101c).</summary>
public enum YakRecognition
{
    /// <summary>SHA-256 есть в реестре загрузок или в <c>source.json</c>: файл скачан YakUI.</summary>
    Sha256,

    /// <summary>Имя и версия есть в каталоге, размер до байта совпал с дистрибутивом этой версии на сервере.</summary>
    ServerSize,

    /// <summary>Без сети: имя и версия есть в кэше каталога — «не проверено с сервером», проверка при следующем запуске.</summary>
    Unverified,
}

/// <summary>Распознанный <c>.yak</c>: пакет каталога, метка — от совпавшего дистрибутива (имя файла не используется).</summary>
public sealed record RecognizedYak(string Name, string Version, DistributionTag? Tag, YakRecognition How);

/// <summary>Размер файла на сервере без скачивания: известен, файла нет (не совпало) или сети нет.</summary>
public readonly record struct RemoteSize(long? Bytes, bool Offline)
{
    public static RemoteSize NoNetwork => new(null, true);
}

/// <summary>
/// FR-101c: перетащенный или добавленный <c>.yak</c> — пакет Rhino Packages, если (1) его SHA-256 есть в реестре загрузок
/// или <c>source.json</c>, иначе (2) имя и версия из <c>manifest.yml</c> есть в каталоге и размер файла до байта совпал с одним из
/// дистрибутивов этой версии на сервере (запрос размера без скачивания). Полной проверки скачиванием нет. Без сети — только имя
/// и версия по кэшу каталога, с пометкой «не проверено с сервером».
/// </summary>
public sealed class YakFileRecognizer
{
    private readonly Func<CatalogSnapshot> _snapshot;
    private readonly Func<string, string?> _knownDownload;
    private readonly Func<string, CancellationToken, Task<RemoteSize>> _remoteSize;

    /// <param name="snapshot">Текущий снимок каталога.</param>
    /// <param name="knownDownload">SHA-256 файла → метка, если он скачан YakUI (реестр загрузок); null — не скачивался.</param>
    /// <param name="remoteSize">Размер файла по ссылке дистрибутива (HEAD).</param>
    public YakFileRecognizer(Func<CatalogSnapshot> snapshot, Func<string, string?> knownDownload,
        Func<string, CancellationToken, Task<RemoteSize>> remoteSize)
    {
        _snapshot = snapshot;
        _knownDownload = knownDownload;
        _remoteSize = remoteSize;
    }

    /// <summary>null — не пакет каталога: обычный сторонний импорт.</summary>
    public async Task<RecognizedYak?> RecognizeAsync(string file, string name, string version, CancellationToken ct = default)
    {
        if (!_snapshot().ByName.TryGetValue(name, out var package))
            return null;
        var catalogVersion = package.Versions.FirstOrDefault(v => BuiltInInstaller.SameVersion(v.Text, version));
        if (catalogVersion is null)
            return null;
        var files = catalogVersion.Files ?? [];

        string sha256;
        await using (var stream = File.OpenRead(file))
            sha256 = Convert.ToHexString(await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false)).ToLowerInvariant();
        if (_knownDownload(sha256) is { } knownTag)
            return new RecognizedYak(package.Name, catalogVersion.Text, files.FirstOrDefault(f => f.Tag.Original == knownTag)?.Tag ?? DistributionTag.Parse(knownTag), YakRecognition.Sha256);

        var length = new FileInfo(file).Length;
        var offline = false;
        foreach (var f in files.Where(f => f.Url is not null))
        {
            var size = await _remoteSize(f.Url!, ct).ConfigureAwait(false);
            if (size.Offline)
            {
                offline = true;
                continue;
            }

            if (size.Bytes == length)
                return new RecognizedYak(package.Name, catalogVersion.Text, f.Tag, YakRecognition.ServerSize);
        }

        return offline ? new RecognizedYak(package.Name, catalogVersion.Text, null, YakRecognition.Unverified) : null;
    }

    /// <summary>Повторная проверка «не проверено с сервером» при запуске с сетью: true — подтверждён, false — нет, null — сети по-прежнему нет.</summary>
    public async Task<bool?> RecheckAsync(string file, string name, string version, CancellationToken ct = default)
    {
        if (!File.Exists(file))
            return false;
        if (!_snapshot().ByName.TryGetValue(name, out var package)
            || package.Versions.FirstOrDefault(v => BuiltInInstaller.SameVersion(v.Text, version)) is not { } catalogVersion)
            return false;
        var length = new FileInfo(file).Length;
        var offline = false;
        foreach (var f in (catalogVersion.Files ?? []).Where(f => f.Url is not null))
        {
            var size = await _remoteSize(f.Url!, ct).ConfigureAwait(false);
            if (size.Offline)
                offline = true;
            else if (size.Bytes == length)
                return true;
        }

        return offline ? null : false;
    }
}
