using System;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;

namespace KemoCard.Mvc.Generators;

/// <summary>
/// 延迟生成 <see cref="Diagnostic"/> 的轻量载体，便于在生成管线中携带诊断信息。
/// 只保存文件路径与文本跨度，不持有 <see cref="Location"/> / <see cref="SyntaxTree"/>，
/// 避免增量管线在缓存中固定旧语法树。
/// </summary>
internal sealed class DiagnosticInfo : IEquatable<DiagnosticInfo>
{
    private readonly DiagnosticDescriptor _descriptor;
    private readonly object[] _messageArgs;
    private readonly string? _filePath;
    private readonly TextSpan _textSpan;
    private readonly LinePositionSpan _lineSpan;
    private readonly bool _hasLocation;

    public DiagnosticInfo(DiagnosticDescriptor descriptor, Location location, params object[] messageArgs)
    {
        _descriptor = descriptor;
        _messageArgs = messageArgs;

        if (location != null && location.IsInSource && location.SourceTree?.FilePath is { } filePath)
        {
            _filePath = filePath;
            _textSpan = location.SourceSpan;
            _lineSpan = location.GetLineSpan().Span;
            _hasLocation = true;
        }
    }

    private DiagnosticInfo(
        DiagnosticDescriptor descriptor,
        object[] messageArgs,
        string? filePath,
        TextSpan textSpan,
        LinePositionSpan lineSpan,
        bool hasLocation)
    {
        _descriptor = descriptor;
        _messageArgs = messageArgs;
        _filePath = filePath;
        _textSpan = textSpan;
        _lineSpan = lineSpan;
        _hasLocation = hasLocation;
    }

    public Diagnostic ToDiagnostic()
    {
        Location location = _hasLocation && _filePath is not null
            ? Location.Create(_filePath, _textSpan, _lineSpan)
            : Location.None;
        return Diagnostic.Create(_descriptor, location, _messageArgs);
    }

    public static Location From(ISymbol symbol)
    {
        var locations = symbol.Locations;
        return locations.Length > 0 ? locations[0] : Location.None;
    }

    public bool Equals(DiagnosticInfo? other)
    {
        if (other is null) return false;
        if (ReferenceEquals(this, other)) return true;

        if (!ReferenceEquals(_descriptor, other._descriptor)
            || _descriptor.Id != other._descriptor.Id
            || _hasLocation != other._hasLocation
            || !_textSpan.Equals(other._textSpan)
            || !_lineSpan.Equals(other._lineSpan)
            || !string.Equals(_filePath, other._filePath, StringComparison.Ordinal)
            || _messageArgs.Length != other._messageArgs.Length)
        {
            return false;
        }

        for (int i = 0; i < _messageArgs.Length; i++)
        {
            if (!Equals(_messageArgs[i], other._messageArgs[i]))
            {
                return false;
            }
        }
        return true;
    }

    public override bool Equals(object? obj) => obj is DiagnosticInfo other && Equals(other);

    public override int GetHashCode()
    {
        unchecked
        {
            int hash = _descriptor.Id.GetHashCode();
            hash = (hash * 397) ^ _hasLocation.GetHashCode();
            hash = (hash * 397) ^ _textSpan.GetHashCode();
            hash = (hash * 397) ^ _lineSpan.GetHashCode();
            hash = (hash * 397) ^ (_filePath?.GetHashCode() ?? 0);
            for (int i = 0; i < _messageArgs.Length; i++)
            {
                hash = (hash * 397) ^ (_messageArgs[i]?.GetHashCode() ?? 0);
            }
            return hash;
        }
    }
}
