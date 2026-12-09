namespace Nagi.Core.OnlineProviders;

public enum ServiceResultStatus
{
    Success,

    SuccessNotFound,

    TemporaryError
}

public class ServiceResult<T> where T : class
{
    private ServiceResult(T? data, ServiceResultStatus status)
    {
        Data = data;
        Status = status;
    }

    public T? Data { get; }

    public ServiceResultStatus Status { get; }

    public bool IsConclusive => Status is not ServiceResultStatus.TemporaryError;

    public static ServiceResult<T> FromSuccess(T data) => new(data, ServiceResultStatus.Success);

    public static ServiceResult<T> FromSuccessNotFound() => new(null, ServiceResultStatus.SuccessNotFound);

    public static ServiceResult<T> FromSuccessOrNotFound(T? data) => data is null ? FromSuccessNotFound() : FromSuccess(data);

    public static ServiceResult<T> FromTemporaryError() => new(null, ServiceResultStatus.TemporaryError);

    public ServiceResult<TOut> Map<TOut>(Func<T, TOut?> map) where TOut : class =>
        Data is not null ? ServiceResult<TOut>.FromSuccessOrNotFound(map(Data))
        : IsConclusive ? ServiceResult<TOut>.FromSuccessNotFound()
        : ServiceResult<TOut>.FromTemporaryError();
}
