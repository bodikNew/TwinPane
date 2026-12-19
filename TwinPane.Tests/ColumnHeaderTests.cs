using Xunit;

namespace TwinPane.Tests;

/// <summary>Стан заголовка колонки: чи відсортовано за ним і який напрям стрілки.</summary>
public class ColumnHeaderTests
{
    static List<string> Track(ColumnHeader h)
    {
        var changed = new List<string>();
        h.PropertyChanged += (_, e) => changed.Add(e.PropertyName!);
        return changed;
    }

    [Fact]
    public void NewHeader_IsNotSorted_AndShowsNoArrow()
    {
        var h = new ColumnHeader();

        Assert.False(h.IsSorted);
        Assert.False(h.IsAscending);
        Assert.False(h.IsDescending);
    }

    [Fact]
    public void Ascending_ShowsUpArrowOnly()
    {
        var h = new ColumnHeader();

        h.SetSort(isSorted: true, descending: false);

        Assert.True(h.IsSorted);
        Assert.True(h.IsAscending);
        Assert.False(h.IsDescending);
    }

    [Fact]
    public void Descending_ShowsDownArrowOnly()
    {
        var h = new ColumnHeader();

        h.SetSort(isSorted: true, descending: true);

        Assert.True(h.IsSorted);
        Assert.False(h.IsAscending);
        Assert.True(h.IsDescending);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NotSorted_NeverShowsAnArrow_WhateverTheDirection(bool descending)
    {
        var h = new ColumnHeader();

        h.SetSort(isSorted: false, descending: descending);

        Assert.False(h.IsSorted);
        Assert.False(h.IsAscending);
        Assert.False(h.IsDescending);
    }

    [Fact]
    public void Direction_CanChangeWhileSorted()
    {
        var h = new ColumnHeader();
        h.SetSort(true, false);

        h.SetSort(true, true);

        Assert.True(h.IsDescending);
        Assert.False(h.IsAscending);
    }

    [Fact]
    public void LosingTheSort_HidesTheArrow()
    {
        var h = new ColumnHeader();
        h.SetSort(true, true);

        h.SetSort(false, true);

        Assert.False(h.IsSorted);
        Assert.False(h.IsDescending);
    }

    [Fact]
    public void Changes_RaiseNotifications_ForEveryAffectedProperty()
    {
        var h = new ColumnHeader();
        var changed = Track(h);

        h.SetSort(true, false);

        Assert.Contains(nameof(ColumnHeader.IsSorted), changed);
        Assert.Contains(nameof(ColumnHeader.IsAscending), changed);
        Assert.Contains(nameof(ColumnHeader.IsDescending), changed);

        changed.Clear();
        h.SetSort(true, true);   // лише напрям: підсвітка лишається, стрілка перевертається

        Assert.DoesNotContain(nameof(ColumnHeader.IsSorted), changed);
        Assert.Contains(nameof(ColumnHeader.IsAscending), changed);
        Assert.Contains(nameof(ColumnHeader.IsDescending), changed);
    }

    [Fact]
    public void SettingTheSameState_RaisesNothing()
    {
        var h = new ColumnHeader { Text = "Name", ArrowSize = 9 };
        h.SetSort(true, true);
        var changed = Track(h);

        h.SetSort(true, true);
        h.Text = "Name";
        h.ArrowSize = 9;

        Assert.Empty(changed);
    }

    [Fact]
    public void TextAndArrowSize_RaiseTheirOwnNotifications()
    {
        var h = new ColumnHeader();
        var changed = Track(h);

        h.Text = "Size";
        h.ArrowSize = 12;

        Assert.Equal(new[] { nameof(ColumnHeader.Text), nameof(ColumnHeader.ArrowSize) }, changed);
        Assert.Equal("Size", h.Text);
        Assert.Equal(12, h.ArrowSize);
    }
}
