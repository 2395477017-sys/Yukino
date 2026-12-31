using Yukino.Domain.Models;
using Yukino.Infrastructure.Database;

namespace Yukino.Core;

/// <summary>
/// 长期记忆服务。P1 仅提供占位：提取/确认/检索在 P3 实现。
/// RetrieveRelevant 当前返回空，避免无脑发送全部记忆。
/// </summary>
public class MemoryService
{
    private readonly MemoryRepository _repo;

    public MemoryService(MemoryRepository repo) => _repo = repo;

    /// <summary>根据当前输入检索相关记忆（P1 暂返回空）。</summary>
    public List<string> RetrieveRelevant(string input) => new();

    public List<Memory> GetAll() => _repo.GetAll();
}
