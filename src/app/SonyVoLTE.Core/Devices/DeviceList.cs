using System.Collections.ObjectModel;

namespace SonyVoLTE.Core.Devices;

/// <summary>기기 표의 줄. 다시 조회해도 남은 기기의 줄을 새로 만들지 않아 선택과 포커스를 지킨다.</summary>
public sealed class DeviceList(DeviceModes allowed, Strings strings) : ObservableCollection<DeviceItem>
{
    /// <summary>줄을 옮기기 전과 후에 부른다. 목록 컨트롤은 옮긴 줄의 선택을 놓친다.</summary>
    public event EventHandler<DeviceItem?>? Moved;

    public void Show(IReadOnlyList<DeviceInfo> devices, Func<DeviceItem?>? selected = null)
    {
        // 없어진 줄을 먼저 지운다. 남은 줄을 옮기면 목록이 그 줄의 선택과 포커스를 놓친다.
        var remaining = devices.Select(device => device.Serial).ToList();
        for (var index = 0; index < Count;)
        {
            if (remaining.Remove(this[index].Serial))
            {
                index++;
            }
            else
            {
                RemoveAt(index);
            }
        }

        // 시리얼을 읽지 못한 기기는 모두 같은 값으로 오므로 앞에서부터 하나씩 짝짓는다.
        for (var index = 0; index < devices.Count; index++)
        {
            var found = index;
            while (found < Count && this[found].Serial != devices[index].Serial)
            {
                found++;
            }

            if (found == Count)
            {
                Insert(index, new DeviceItem(devices[index], allowed, strings));
                continue;
            }

            if (found != index)
            {
                var chosen = selected?.Invoke();
                Move(found, index);
                Moved?.Invoke(this, chosen);
            }

            this[index].Update(devices[index]);
        }
    }

    /// <summary>언어가 바뀌면 번역한 값을 다시 읽게 한다.</summary>
    public void Refresh()
    {
        foreach (var item in this)
        {
            item.Refresh();
        }
    }
}
