using BuildZync.Domain.Common;

namespace BuildZync.Domain.Modules.Procurement;

/// <summary>M6-01 material request create + PM approve/reject (Auth-independent).</summary>
public static class MaterialRequestService
{
    public static ProcurementResult<MaterialRequest> Create(
        ActorContext supervisor,
        Guid projectId,
        Guid taskId,
        string materialName,
        string specification,
        string unit,
        decimal requestedQty,
        DateOnly needByDate,
        DateTimeOffset createdAt,
        Guid? requestId = null)
    {
        var scope = ProcurementActorScope.EnsureAssignedSupervisor(supervisor, projectId);
        if (!scope.IsSuccess)
            return ProcurementResult<MaterialRequest>.Fail(scope.Error!.Code, scope.Error.Message);

        if (string.IsNullOrWhiteSpace(materialName) ||
            string.IsNullOrWhiteSpace(specification) ||
            string.IsNullOrWhiteSpace(unit))
        {
            return ProcurementResult<MaterialRequest>.Fail(
                ProcurementErrorCode.ValidationFailed,
                "material_name, specification and unit are required.");
        }

        if (requestedQty <= 0)
        {
            return ProcurementResult<MaterialRequest>.Fail(
                ProcurementErrorCode.ValidationFailed,
                "requested_qty must be greater than zero.");
        }

        var request = new MaterialRequest(
            requestId ?? Guid.NewGuid(),
            projectId,
            taskId,
            supervisor.UserId,
            materialName.Trim(),
            specification.Trim(),
            unit.Trim(),
            requestedQty,
            needByDate,
            MaterialRequestStatus.PendingPM,
            createdAt);

        return ProcurementResult<MaterialRequest>.Ok(request);
    }

    public static ProcurementResult<MaterialRequest> ApproveForQuote(
        ActorContext pm,
        MaterialRequest request,
        DateTimeOffset reviewedAt)
    {
        var scope = ProcurementActorScope.EnsureAssignedPm(pm, request.ProjectId);
        if (!scope.IsSuccess)
            return ProcurementResult<MaterialRequest>.Fail(scope.Error!.Code, scope.Error.Message);

        if (request.Status != MaterialRequestStatus.PendingPM)
        {
            return ProcurementResult<MaterialRequest>.Fail(
                ProcurementErrorCode.InvalidRequestState,
                $"ApproveForQuote requires PendingPM, was {request.Status}.");
        }

        return ProcurementResult<MaterialRequest>.Ok(request with
        {
            Status = MaterialRequestStatus.ApprovedForQuote,
            ReviewedByPmUserId = pm.UserId,
            RejectionReason = null
        });
    }

    public static ProcurementResult<MaterialRequest> Reject(
        ActorContext pm,
        MaterialRequest request,
        string reason)
    {
        var scope = ProcurementActorScope.EnsureAssignedPm(pm, request.ProjectId);
        if (!scope.IsSuccess)
            return ProcurementResult<MaterialRequest>.Fail(scope.Error!.Code, scope.Error.Message);

        if (request.Status != MaterialRequestStatus.PendingPM)
        {
            return ProcurementResult<MaterialRequest>.Fail(
                ProcurementErrorCode.InvalidRequestState,
                $"Reject requires PendingPM, was {request.Status}.");
        }

        if (string.IsNullOrWhiteSpace(reason))
        {
            return ProcurementResult<MaterialRequest>.Fail(
                ProcurementErrorCode.ValidationFailed,
                "rejection reason is required.");
        }

        return ProcurementResult<MaterialRequest>.Ok(request with
        {
            Status = MaterialRequestStatus.Rejected,
            ReviewedByPmUserId = pm.UserId,
            RejectionReason = reason.Trim()
        });
    }

    public static ProcurementResult<MaterialRequest> MarkOrdered(MaterialRequest request)
    {
        if (request.Status != MaterialRequestStatus.ApprovedForQuote)
        {
            return ProcurementResult<MaterialRequest>.Fail(
                ProcurementErrorCode.InvalidRequestState,
                $"MarkOrdered requires ApprovedForQuote, was {request.Status}.");
        }

        return ProcurementResult<MaterialRequest>.Ok(
            request with { Status = MaterialRequestStatus.Ordered });
    }

    public static ProcurementResult<MaterialRequest> MarkFulfilled(MaterialRequest request)
    {
        if (request.Status != MaterialRequestStatus.Ordered)
        {
            return ProcurementResult<MaterialRequest>.Fail(
                ProcurementErrorCode.InvalidRequestState,
                $"MarkFulfilled requires Ordered, was {request.Status}.");
        }

        return ProcurementResult<MaterialRequest>.Ok(
            request with { Status = MaterialRequestStatus.Fulfilled });
    }
}
