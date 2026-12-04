using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.ModelBinding.Validation;

namespace ETOMS_API.Utils;

// Tham số CancellationToken của action KHÔNG gắn với việc người dùng đóng trang / chuyển trang (04/12).
// Database ở xa (~200 ms/lượt): huỷ giữa chừng một câu SQL không tiết kiệm được gì mà còn hại —
//  - MySql.Data huỷ bằng cách mở THÊM một kết nối mới tới máy chủ để gửi KILL QUERY (bắt tay SSL ~1 s);
//  - kết nối đang dùng có thể bị huỷ socket rồi quay lại nhóm, request sau ném
//    "Unable to write data ... aborted by the software in your host machine";
//  - Visual Studio dừng ở TaskCanceledException mỗi lần người dùng chuyển trang nhanh.
// Câu SQL của web đều ngắn: chạy cho xong rồi bỏ kết quả rẻ hơn nhiều. Token vẫn huỷ khi máy chủ tắt (ApplicationStopping).
public sealed class RunToCompletionCancellationBinderProvider : IModelBinderProvider
{
    public IModelBinder? GetBinder(ModelBinderProviderContext context)
        => context.Metadata.ModelType == typeof(CancellationToken) ? new Binder() : null;

    private sealed class Binder : IModelBinder
    {
        public Task BindModelAsync(ModelBindingContext bindingContext)
        {
            var token = bindingContext.HttpContext.RequestServices
                .GetRequiredService<IHostApplicationLifetime>().ApplicationStopping;
            object model = token;
            bindingContext.ValidationState.Add(model, new ValidationStateEntry { SuppressValidation = true });
            bindingContext.Result = ModelBindingResult.Success(model);
            return Task.CompletedTask;
        }
    }
}
