using Yukino.Domain.Models;
using Yukino.Infrastructure.Database;

namespace Yukino.Core;

/// <summary>
/// 关系服务。P1 仅保证初始状态（Stage A）可读；评分与阶段转换在 P4 实现。
/// </summary>
public class RelationshipService
{
    private readonly RelationshipRepository _repo;

    public RelationshipService(RelationshipRepository repo) => _repo = repo;

    public RelationshipState GetCurrent() => _repo.EnsureInitial();
}
