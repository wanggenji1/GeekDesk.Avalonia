using GeekDesk.Constant;
using GeekDesk.Util;
using System;
using System.ComponentModel;

/// <summary>
/// 图标信息
/// </summary>
namespace GeekDesk.ViewModel
{
    [Serializable]
    public class IconInfo : INotifyPropertyChanged
    {
        private string path; //路径
        private string name; //文件名
        private int count = 0; //打开次数
        [field: NonSerialized]
        private CompatBitmapImage bitmapImage; //位图
        private byte[] imageByteArr; //图片 byte数组
        private string content; //显示信息
        private bool adminStartUp = false; //始终管理员方式启动  默认否
        private byte[] defaultImage; //默认图标
        private string startArg; //启动参数
        private string lnkPath;

        private string relativePath; //相对路径

        // 字体图标与着色（Avalonia 扩展；旧 Data 缺这些字段时反序列化为 null/空，行为退回图片图标）
        private string menuGeometry;      // SVG path 数据（与菜单图标同格式）
        private string geometryColor;     // 纯色 HEX
        private string gradientColor1;    // 渐变起始色 HEX
        private string gradientColor2;    // 渐变结束色 HEX
        private int gradientDirection;    // 渐变方向：0 水平 1 垂直 2 对角

        private IconType iconType = IconType.OTHER;

        private bool isChecked = false; //是否选中


        public bool IsChecked_NoWrite
        {
            get
            {
                return isChecked;
            }
            set
            {
                isChecked = value;
                OnPropertyChanged("IsChecked_NoWrite");
            }
        }

        public string RelativePath_NoWrite
        {
            get
            {
                return relativePath;
            }
            set
            {
                relativePath = value;
            }
        }

        public string RelativePath
        {
            get
            {
                return relativePath;
            }
            set
            {
                relativePath = value;
                OnPropertyChanged("RelativePath");
            }
        }

        public string LnkPath_NoWrite
        {
            get
            {
                return lnkPath;
            }
            set
            {
                lnkPath = value;
            }
        }
        public string LnkPath
        {
            get
            {
                return lnkPath;
            }
            set
            {
                lnkPath = value;
                OnPropertyChanged("LnkPath");
            }
        }

        public string StartArg
        {
            get
            {
                return startArg;
            }
            set
            {
                startArg = value;
                OnPropertyChanged("StartArg");
            }
        }
        public string StartArg_NoWrite
        {
            get
            {
                return startArg;
            }
            set
            {
                startArg = value;
            }
        }

        public IconType IconType
        {
            get
            {
                if (iconType == 0) return IconType.OTHER;
                return iconType;
            }
            set
            {
                iconType = value;
                OnPropertyChanged("IconType");
            }
        }

        public byte[] DefaultImage
        {
            get
            {
                return defaultImage;
            }
            set
            {
                defaultImage = value;
                OnPropertyChanged("DefaultImage");
            }
        }

        public byte[] DefaultImage_NoWrite
        {
            get
            {
                return defaultImage;
            }
            set
            {
                defaultImage = value;
            }
        }

        public bool AdminStartUp
        {
            get
            {
                return adminStartUp;
            }
            set
            {
                adminStartUp = value;
                OnPropertyChanged("AdminStartUp");
            }
        }

        public int Count
        {
            get
            {
                return count;
            }
            set
            {
                count = value;
                if (StringUtil.IsEmpty(Path))
                {
                    Content = Name + "\n使用次数: " + Count;
                }
                else
                {
                    Content = Path + "\n" + Name + "\n使用次数: " + Count;
                }
                OnPropertyChanged("Count");
            }
        }

        public string Name
        {
            get
            {
                return name;
            }
            set
            {
                name = value;
                if (StringUtil.IsEmpty(Path))
                {
                    Content = Name + "\n使用次数: " + Count;
                }
                else
                {
                    Content = Path + "\n" + Name + "\n使用次数: " + Count;
                }
                OnPropertyChanged("Name");
            }
        }

        public string Name_NoWrite
        {
            get
            {
                return name;
            }
            set
            {
                name = value;
                if (StringUtil.IsEmpty(Path))
                {
                    content = Name + "\n使用次数: " + Count;
                }
                else
                {
                    content = Path + "\n" + Name + "\n使用次数: " + Count;
                }
            }
        }

        public string Path
        {
            get
            {
                return path;
            }
            set
            {
                path = value;
                if (StringUtil.IsEmpty(Path))
                {
                    Content = Name + "\n使用次数: " + Count;
                }
                else
                {
                    Content = Path + "\n" + Name + "\n使用次数: " + Count;
                }
                OnPropertyChanged("Path");
            }
        }

        public string Path_NoWrite
        {
            get
            {
                return path;
            }
            set
            {
                path = value;
                if (StringUtil.IsEmpty(Path))
                {
                    content = Name + "\n使用次数: " + Count;
                }
                else
                {
                    content = Path + "\n" + Name + "\n使用次数: " + Count;
                }
            }
        }


        public CompatBitmapImage BitmapImage
        {
            get
            {
                if (bitmapImage == null)
                {
                    bitmapImage = CompatImageUtil.ByteArrToImage(ImageByteArr);
                }
                return bitmapImage;
            }
            set
            {
                bitmapImage = value;
                ImageByteArr = CompatImageUtil.BitmapImageToByte(bitmapImage);
                OnPropertyChanged("BitmapImage");
            }
        }

        /// <summary>
        /// 会话恢复时强制重建位图：锁屏/休眠后 WIC 解码缓存失效，旧的 BitmapImage
        /// 对象还在、尺寸也正常，但 WPF 已经画不出来。丢弃旧对象并通知绑定重新取图，
        /// 让 Image.Source 拿到一份刚解码的新位图。
        /// </summary>
        public void RefreshBitmap()
        {
            bitmapImage = null;
            OnPropertyChanged("BitmapImage");
        }

        public CompatBitmapImage BitmapImage_NoWrite
        {
            get
            {
                return CompatImageUtil.ByteArrToImage(ImageByteArr_NoWrite);
            }
            set
            {
                bitmapImage = value;
                ImageByteArr_NoWrite = CompatImageUtil.BitmapImageToByte(bitmapImage);
                OnPropertyChanged("BitmapImage_NoWrite");
            }
        }


        public byte[] ImageByteArr
        {
            get
            {

                return imageByteArr;
            }
            set
            {
                imageByteArr = value;
                OnPropertyChanged("ImageByteArr");
            }
        }

        public byte[] ImageByteArr_NoWrite
        {
            get
            {

                return imageByteArr;
            }
            set
            {
                imageByteArr = value;
            }
        }

        public string Content
        {
            get
            {
                return content;
            }
            set
            {
                content = value;
                OnPropertyChanged("Content");
            }
        }


        public string Content_NoWrite
        {
            get
            {
                return content;
            }
            set
            {
                content = value;
            }
        }

        /// <summary>字体图标 SVG path；非空时图标按钮优先渲染字体图标而不是位图。</summary>
        public string MenuGeometry
        {
            get { return menuGeometry; }
            set { menuGeometry = value; OnPropertyChanged("MenuGeometry"); }
        }
        public string MenuGeometry_NoWrite
        {
            get { return menuGeometry; }
            set { menuGeometry = value; }
        }

        public string GeometryColor
        {
            get { return geometryColor; }
            set { geometryColor = value; OnPropertyChanged("GeometryColor"); }
        }
        public string GeometryColor_NoWrite
        {
            get { return geometryColor; }
            set { geometryColor = value; }
        }

        public string GradientColor1
        {
            get { return gradientColor1; }
            set { gradientColor1 = value; OnPropertyChanged("GradientColor1"); }
        }
        public string GradientColor1_NoWrite
        {
            get { return gradientColor1; }
            set { gradientColor1 = value; }
        }

        public string GradientColor2
        {
            get { return gradientColor2; }
            set { gradientColor2 = value; OnPropertyChanged("GradientColor2"); }
        }
        public string GradientColor2_NoWrite
        {
            get { return gradientColor2; }
            set { gradientColor2 = value; }
        }

        public int GradientDirection
        {
            get { return gradientDirection; }
            set { gradientDirection = value; OnPropertyChanged("GradientDirection"); }
        }
        public int GradientDirection_NoWrite
        {
            get { return gradientDirection; }
            set { gradientDirection = value; }
        }

        [field: NonSerializedAttribute()]
        public event PropertyChangedEventHandler PropertyChanged;
        private void OnPropertyChanged(string propertyName)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
            if (propertyName!=null && !propertyName.Contains("NoWrite"))
            {
            }
        }


    }
}