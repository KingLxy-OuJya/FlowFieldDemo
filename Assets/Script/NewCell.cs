using UnityEngine;

//格子句柄,只保存索引和中心点,其余属性都在NewFlowField的数组里
public readonly struct NewCell
{
    //格子索引
    public readonly int index;

    //格子中心(网格的y对应世界z)
    public readonly Vector2 center;

    public NewCell(int index, Vector2 center)
    {
        this.index = index;
        this.center = center;
    }

    //无效格子,越界时用它
    public static readonly NewCell invalid = new NewCell(-1, Vector2.zero);

    //是否有效
    public bool isValid => index >= 0;

    //格子中心的世界坐标
    public Vector3 center3 => new Vector3(center.x, 0f, center.y);

    public override string ToString() => $"Cell[{index}] @ {center}";
}
