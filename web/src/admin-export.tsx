import { DownloadIcon } from '@primer/octicons-react';
import { AutoLayout, Button, Heading, SmoothSurface, Text } from 'polyui';

const archive = {
  href: '/api/export/zip',
  download: 'photoviewer-batch.zip',
};

export function AdminExport() {
  return (
    <AutoLayout as="section" width="fill" maxWidth={680} direction="vertical" aria-labelledby="export-heading"
      gap="var(--pk-space-4)">
      <Heading level={2} id="export-heading" variant="heading-3-strong">批量导出</Heading>
      <AutoLayout.Item as={SmoothSurface} width="fill" radius="xl" border padding="5">
        <AutoLayout width={{ fixed: '100%' }} direction="vertical" gap="var(--pk-space-4)">
          <Text as="p" color="secondary">
            ZIP 包含完整人员清单和原始照片。单批 ZIP 可直接重新导入，分批 ZIP 可解压后逐个导入批次文件夹。
          </Text>
          <Button as="a" {...archive} variant="primary" depth size="lg" leadingVisual={DownloadIcon}>
            下载全部资料 ZIP
          </Button>
        </AutoLayout>
      </AutoLayout.Item>
    </AutoLayout>
  );
}
